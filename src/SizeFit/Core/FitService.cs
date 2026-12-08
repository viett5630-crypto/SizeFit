using SizeFit.Compression;

namespace SizeFit.Core;

/// <summary>
/// Coordinates one compression run: validates inputs and byte limits, delegates to
/// ImageFit or PdfFit, verifies closed output files on disk, and cleans up temp files.
/// </summary>
public sealed class FitService : IDisposable
{
    private readonly ImageFit _imageFit;
    private readonly PdfFit _pdfFit;
    private readonly object _tempLock = new();
    private string? _activePendingTempDir;

    public FitService(string? explicitQpdfPath = null)
    {
        _imageFit = new ImageFit();
        _pdfFit = new PdfFit(explicitQpdfPath);
    }

    public FitResult Run(
        string inputPath,
        long limitBytes,
        IProgress<FitProgress>? progress = null,
        CancellationToken cancellationToken = default,
        bool rasterFallbackOnly = false,
        string? explicitOutputDirectory = null)
    {
        DiscardPendingTemp();

        if (limitBytes <= 0)
        {
            return new FitResult(
                FitStatus.CompressorError,
                FitFileKind.Unknown,
                inputPath,
                0,
                limitBytes,
                null,
                null,
                null,
                "Mức dung lượng phải lớn hơn 0 byte."
            );
        }

        if (string.IsNullOrWhiteSpace(inputPath) || !File.Exists(inputPath))
        {
            return new FitResult(
                FitStatus.ReadError,
                FitFileKind.Unknown,
                inputPath ?? string.Empty,
                0,
                limitBytes,
                null,
                null,
                null,
                "Không tìm thấy file nguồn."
            );
        }

        inputPath = SafetyGuards.NormalizeFullPath(inputPath);

        long originalBytes;
        try
        {
            var info = new FileInfo(inputPath);
            originalBytes = info.Length;
            using var _ = File.Open(inputPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new FitResult(
                FitStatus.ReadError,
                FitFileKind.Unknown,
                inputPath,
                0,
                limitBytes,
                null,
                null,
                null,
                $"Không đọc được file nguồn: {ex.Message}"
            );
        }

        if (originalBytes > SafetyGuards.MaxInputFileBytes)
        {
            return new FitResult(
                FitStatus.InvalidOrCorruptFile,
                DetectKind(inputPath),
                inputPath,
                originalBytes,
                limitBytes,
                null,
                null,
                null,
                "File nguồn vượt quá giới hạn an toàn 512 MB."
            );
        }

        FitFileKind kind = DetectKind(inputPath);
        if (kind == FitFileKind.Unknown)
        {
            return new FitResult(
                FitStatus.UnsupportedFormat,
                FitFileKind.Unknown,
                inputPath,
                originalBytes,
                limitBytes,
                null,
                null,
                null,
                "SizeFit hỗ trợ nén file JPEG (.jpg, .jpeg), PNG (.png) hoặc PDF (.pdf)."
            );
        }

        if (originalBytes == 0)
        {
            return new FitResult(
                FitStatus.InvalidOrCorruptFile,
                kind,
                inputPath,
                originalBytes,
                limitBytes,
                null,
                null,
                null,
                "File nguồn rỗng (0 byte)."
            );
        }

        string? formatError = ValidateFormatQuick(inputPath, kind);
        if (formatError is not null)
        {
            return new FitResult(
                FitStatus.InvalidOrCorruptFile,
                kind,
                inputPath,
                originalBytes,
                limitBytes,
                null,
                null,
                null,
                formatError
            );
        }

        if (originalBytes < limitBytes)
        {
            return new FitResult(
                FitStatus.AlreadyUnderLimit,
                kind,
                inputPath,
                originalBytes,
                limitBytes,
                originalBytes,
                inputPath,
                null,
                "File gốc đã nhỏ hơn mức đã chọn."
            );
        }

        string runTempDir = Path.Combine(Path.GetTempPath(), "SizeFit", $"run-{Guid.NewGuid():N}");
        Directory.CreateDirectory(runTempDir);
        bool keepRunTempDirForPendingSave = false;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (kind is FitFileKind.Jpeg or FitFileKind.Png)
            {
                var outcome = _imageFit.CompressToFit(inputPath, kind, limitBytes, runTempDir, progress, cancellationToken);
                return FinalizeOutcome(
                    inputPath, kind, originalBytes, limitBytes, runTempDir,
                    outcome.ReachedLimit, outcome.BestTempPath,
                    outcome.ConfigUsed, outcome.ErrorStatus, outcome.ErrorMessage,
                    isRasterized: false,
                    explicitOutputDirectory,
                    ref keepRunTempDirForPendingSave);
            }
            else
            {
                var outcome = _pdfFit.CompressToFit(
                    inputPath, limitBytes, runTempDir, progress, cancellationToken, rasterFallbackOnly);
                return FinalizeOutcome(
                    inputPath, kind, originalBytes, limitBytes, runTempDir,
                    outcome.ReachedLimit, outcome.BestTempPath,
                    outcome.ConfigUsed, outcome.ErrorStatus, outcome.ErrorMessage,
                    isRasterized: outcome.IsRasterized,
                    explicitOutputDirectory,
                    ref keepRunTempDirForPendingSave);
            }
        }
        catch (OperationCanceledException)
        {
            return new FitResult(
                FitStatus.Cancelled,
                kind,
                inputPath,
                originalBytes,
                limitBytes,
                null,
                null,
                null,
                "Đã hủy thao tác nén."
            );
        }
        finally
        {
            if (!keepRunTempDirForPendingSave)
            {
                TryDeleteDirectory(runTempDir);
            }
        }
    }

    public FitResult CommitPendingSmallest(FitResult notReachedResult)
    {
        if (notReachedResult.Status != FitStatus.NotReached ||
            string.IsNullOrWhiteSpace(notReachedResult.PendingSmallestTempPath) ||
            !File.Exists(notReachedResult.PendingSmallestTempPath))
        {
            return notReachedResult with
            {
                Status = FitStatus.ReadError,
                Reason = "Bản nén tạm không còn tồn tại để lưu."
            };
        }

        try
        {
            string destPath = MoveTempToUniqueDestination(
                notReachedResult.PendingSmallestTempPath,
                notReachedResult.InputPath,
                notReachedResult.FileKind);

            long finalBytes = new FileInfo(destPath).Length;
            DiscardPendingTemp();

            return notReachedResult with
            {
                ResultBytes = finalBytes,
                UsableOutputPath = destPath,
                PendingSmallestTempPath = null
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return notReachedResult with
            {
                Status = FitStatus.WriteError,
                Reason = $"Không ghi được file đầu ra: {ex.Message}"
            };
        }
    }

    public void DiscardPendingTemp()
    {
        lock (_tempLock)
        {
            if (_activePendingTempDir is not null)
            {
                TryDeleteDirectory(_activePendingTempDir);
                _activePendingTempDir = null;
            }
        }
    }

    public void Dispose()
    {
        DiscardPendingTemp();
    }

    private FitResult FinalizeOutcome(
        string inputPath,
        FitFileKind kind,
        long originalBytes,
        long limitBytes,
        string runTempDir,
        bool reachedLimit,
        string? bestTempPath,
        string? configUsed,
        FitStatus? errorStatus,
        string? errorMessage,
        bool isRasterized,
        string? explicitOutputDirectory,
        ref bool keepRunTempDirForPendingSave)
    {
        if (errorStatus is not null)
        {
            return new FitResult(
                errorStatus.Value,
                kind,
                inputPath,
                originalBytes,
                limitBytes,
                null,
                null,
                null,
                errorMessage ?? "Lỗi không xác định."
            );
        }

        if (bestTempPath is null || !File.Exists(bestTempPath))
        {
            return new FitResult(
                FitStatus.CompressorError,
                kind,
                inputPath,
                originalBytes,
                limitBytes,
                null,
                null,
                null,
                "Không tìm thấy file tạm sau khi nén."
            );
        }

        long measuredTempBytes = new FileInfo(bestTempPath).Length;

        if (reachedLimit && measuredTempBytes < limitBytes)
        {
            try
            {
                string destPath = MoveTempToUniqueDestination(
                    bestTempPath, inputPath, kind, ".fit", explicitOutputDirectory);
                long finalBytes = new FileInfo(destPath).Length;
                if (finalBytes >= limitBytes)
                {
                    TryDeleteFile(destPath);
                    return new FitResult(
                        FitStatus.CompressorError,
                        kind,
                        inputPath,
                        originalBytes,
                        limitBytes,
                        finalBytes,
                        null,
                        null,
                        "Dung lượng file sau khi ghi không đạt ngưỡng yêu cầu."
                    );
                }

                return new FitResult(
                    FitStatus.Success,
                    kind,
                    inputPath,
                    originalBytes,
                    limitBytes,
                    finalBytes,
                    destPath,
                    null,
                    "Nén đạt dưới mức đã chọn.",
                    configUsed,
                    CanRasterizeFallback: false,
                    IsRasterized: isRasterized,
                    ConvertedPngToJpeg: kind == FitFileKind.Png
                );
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new FitResult(
                    FitStatus.WriteError,
                    kind,
                    inputPath,
                    originalBytes,
                    limitBytes,
                    null,
                    null,
                    null,
                    $"Không ghi được file kết quả: {ex.Message}"
                );
            }
        }

        keepRunTempDirForPendingSave = true;
        lock (_tempLock)
        {
            _activePendingTempDir = runTempDir;
        }

        return new FitResult(
            FitStatus.NotReached,
            kind,
            inputPath,
            originalBytes,
            limitBytes,
            measuredTempBytes,
            null,
            bestTempPath,
            "Chưa đạt dưới mức đã chọn.",
            configUsed,
            CanRasterizeFallback: kind == FitFileKind.Pdf && !isRasterized,
            IsRasterized: isRasterized,
            ConvertedPngToJpeg: kind == FitFileKind.Png
        );
    }

    public static FitFileKind DetectKind(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".jpg" or ".jpeg" => FitFileKind.Jpeg,
            ".png" => FitFileKind.Png,
            ".pdf" => FitFileKind.Pdf,
            _ => FitFileKind.Unknown
        };
    }

    private static string? ValidateFormatQuick(string inputPath, FitFileKind kind)
    {
        if (kind is FitFileKind.Jpeg or FitFileKind.Png)
        {
            byte[] head = new byte[8];
            using var fs = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            int read = fs.Read(head, 0, head.Length);
            bool ok = kind == FitFileKind.Png
                ? ImageFit.IsValidPngHeader(head.AsSpan(0, read))
                : ImageFit.IsValidJpegHeader(head.AsSpan(0, read));
            if (!ok)
            {
                string fmt = kind == FitFileKind.Png ? "PNG" : "JPEG";
                return $"File không đúng định dạng {fmt} hợp lệ hoặc đã bị hỏng.";
            }
            return null;
        }

        if (kind == FitFileKind.Pdf)
        {
            if (!PdfFit.IsValidPdfHeader(inputPath))
            {
                return "File không đúng định dạng PDF hợp lệ hoặc đã bị hỏng.";
            }
            return null;
        }

        return null;
    }

    public static string MoveTempToUniqueDestination(
        string tempFilePath,
        string originalInputPath,
        FitFileKind kind,
        string suffixTag = ".fit",
        string? explicitOutputDirectory = null)
    {
        string dir = !string.IsNullOrWhiteSpace(explicitOutputDirectory)
            ? SafetyGuards.NormalizeFullPath(explicitOutputDirectory)
            : (Path.GetDirectoryName(originalInputPath) ?? Environment.CurrentDirectory);
        Directory.CreateDirectory(dir);
        string baseName = Path.GetFileNameWithoutExtension(originalInputPath);
        string ext = kind == FitFileKind.Png
            ? ".jpg"
            : Path.GetExtension(originalInputPath);
        if (string.IsNullOrEmpty(ext))
        {
            ext = kind == FitFileKind.Pdf ? ".pdf" : ".jpg";
        }

        string stagingPath = Path.Combine(dir, $".sizefit.{Guid.NewGuid():N}.tmp");
        try
        {
            File.Copy(tempFilePath, stagingPath, overwrite: false);
            using (var fs = new FileStream(stagingPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                fs.Flush(flushToDisk: true);
            }

            for (int suffix = 0; suffix < 1000; suffix++)
            {
                string candidateName = suffix == 0
                    ? $"{baseName}{suffixTag}{ext}"
                    : $"{baseName}{suffixTag} ({suffix + 1}){ext}";
                string destPath = Path.Combine(dir, candidateName);

                if (File.Exists(destPath)) continue;

                try
                {
                    File.Move(stagingPath, destPath, overwrite: false);
                    TryDeleteFile(tempFilePath);
                    return destPath;
                }
                catch (IOException) when (File.Exists(destPath))
                {
                    // Concurrent file collision; continue to next suffix.
                }
            }

            throw new IOException("Không tìm được tên file đích khả dụng sau 1000 lần thử.");
        }
        finally
        {
            TryDeleteFile(stagingPath);
        }
    }

    public static string MoveTempToExactOrUniquePath(string tempFilePath, string targetFilePath)
    {
        string dir = Path.GetDirectoryName(targetFilePath) ?? Environment.CurrentDirectory;
        string baseName = Path.GetFileNameWithoutExtension(targetFilePath);
        string ext = Path.GetExtension(targetFilePath);

        string stagingPath = Path.Combine(dir, $".sizefit.{Guid.NewGuid():N}.tmp");
        try
        {
            File.Copy(tempFilePath, stagingPath, overwrite: false);
            using (var fs = new FileStream(stagingPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                fs.Flush(flushToDisk: true);
            }

            for (int suffix = 0; suffix < 1000; suffix++)
            {
                string destPath = suffix == 0
                    ? targetFilePath
                    : Path.Combine(dir, $"{baseName} ({suffix + 1}){ext}");

                if (File.Exists(destPath)) continue;

                try
                {
                    File.Move(stagingPath, destPath, overwrite: false);
                    TryDeleteFile(tempFilePath);
                    return destPath;
                }
                catch (IOException) when (File.Exists(destPath))
                {
                    // Concurrent collision; advance suffix.
                }
            }

            throw new IOException("Không tìm được tên file đích khả dụng.");
        }
        finally
        {
            TryDeleteFile(stagingPath);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Ignore cleanup failure.
        }
    }

    private static void TryDeleteDirectory(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // Ignore cleanup failure.
        }
    }
}
