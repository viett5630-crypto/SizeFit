using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using SizeFit.Core;

namespace SizeFit.Compression;

/// <summary>
/// Compresses a JPEG or PNG image from the original source file by reducing quality first
/// and only downscaling resolution after hitting the quality floor.
/// </summary>
public sealed class ImageFit
{
    private const int ExifOrientationTagId = 0x0112;

    private static readonly int[] QualityOnlySteps = [92, 85, 78, 70, 62, 54, 46, 38];
    private static readonly (double Scale, int Quality)[] ResizeSteps =
    [
        (0.85, 72),
        (0.85, 58),
        (0.85, 44),
        (0.72, 65),
        (0.72, 50),
        (0.60, 60),
        (0.60, 45),
        (0.48, 55),
        (0.48, 40),
        (0.38, 50),
        (0.38, 36),
        (0.28, 45),
        (0.28, 32),
        (0.20, 40),
        (0.20, 30),
        (0.14, 32),
    ];

    public sealed record TrialOutcome(
        bool ReachedLimit,
        string? BestTempPath,
        long? BestBytes,
        string? ConfigUsed,
        FitStatus? ErrorStatus = null,
        string? ErrorMessage = null
    );

    public TrialOutcome CompressToFit(
        string inputPath,
        FitFileKind kind,
        long limitBytes,
        string runTempDir,
        IProgress<FitProgress>? progress,
        CancellationToken cancellationToken)
    {
        byte[] sourceBytes;
        try
        {
            long len = new FileInfo(inputPath).Length;
            if (len > SafetyGuards.MaxInputFileBytes)
            {
                return new TrialOutcome(false, null, null, null, FitStatus.InvalidOrCorruptFile,
                    "File ảnh vượt quá giới hạn an toàn 512 MB.");
            }
            sourceBytes = File.ReadAllBytes(inputPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new TrialOutcome(false, null, null, null, FitStatus.ReadError, $"Không đọc được file ảnh: {ex.Message}");
        }

        bool validHeader = kind == FitFileKind.Png
            ? IsValidPngHeader(sourceBytes)
            : IsValidJpegHeader(sourceBytes);

        if (!validHeader)
        {
            string fmt = kind == FitFileKind.Png ? "PNG" : "JPEG";
            return new TrialOutcome(false, null, null, null, FitStatus.InvalidOrCorruptFile,
                $"File không đúng định dạng {fmt} hợp lệ hoặc đã bị hỏng.");
        }

        ImageCodecInfo? jpegCodec = ImageCodecInfo
            .GetImageEncoders()
            .FirstOrDefault(c => string.Equals(c.MimeType, "image/jpeg", StringComparison.OrdinalIgnoreCase));

        if (jpegCodec is null)
        {
            return new TrialOutcome(false, null, null, null, FitStatus.CompressorError, "Không tìm thấy bộ mã hóa JPEG của Windows.");
        }

        try
        {
            using var ms = new MemoryStream(sourceBytes, writable: false);
            using var original = Image.FromStream(ms, useEmbeddedColorManagement: true, validateImageData: true);

            ApplyExifOrientation(original);

            int origW = original.Width;
            int origH = original.Height;
            if (!SafetyGuards.IsSafeImageDimensions(origW, origH))
            {
                return new TrialOutcome(false, null, null, null, FitStatus.InvalidOrCorruptFile,
                    "Kích thước ảnh không hợp lệ hoặc vượt ngưỡng an toàn (tối đa 100 MP).");
            }

            int totalAttempts = QualityOnlySteps.Length + ResizeSteps.Length;
            int attempt = 0;

            string? smallestTempPath = null;
            long smallestBytes = long.MaxValue;
            string? smallestConfig = null;

            void RecordCandidate(string candidatePath, string configName)
            {
                long size = new FileInfo(candidatePath).Length;
                if (size < smallestBytes)
                {
                    if (smallestTempPath is not null && !string.Equals(smallestTempPath, candidatePath, StringComparison.OrdinalIgnoreCase))
                    {
                        TryDeleteFile(smallestTempPath);
                    }
                    smallestTempPath = candidatePath;
                    smallestBytes = size;
                    smallestConfig = configName;
                }
                else
                {
                    TryDeleteFile(candidatePath);
                }
            }

            // Phase 1: Keep original resolution, step down JPEG quality (PNGs are flattened onto white as JPEG).
            foreach (int q in QualityOnlySteps)
            {
                cancellationToken.ThrowIfCancellationRequested();
                attempt++;
                progress?.Report(new FitProgress($"Đang thử ảnh gốc Q={q}...", attempt, totalAttempts));

                string tmpOut = Path.Combine(runTempDir, $"img_try_{attempt}.jpg");
                SaveJpeg(original, origW, origH, q, jpegCodec, tmpOut);

                long outBytes = new FileInfo(tmpOut).Length;
                string cfg = $"{origW}x{origH} Q={q}";
                if (outBytes < limitBytes)
                {
                    if (smallestTempPath is not null) TryDeleteFile(smallestTempPath);
                    return new TrialOutcome(true, tmpOut, outBytes, cfg);
                }

                RecordCandidate(tmpOut, cfg);
            }

            // Phase 2: Downscale resolution progressively only after hitting the quality floor.
            foreach (var (scale, q) in ResizeSteps)
            {
                cancellationToken.ThrowIfCancellationRequested();
                attempt++;

                int targetW = Math.Max(1, (int)Math.Round(origW * scale));
                int targetH = Math.Max(1, (int)Math.Round(origH * scale));
                if (targetW < 64 && targetH < 64 && origW >= 64 && origH >= 64)
                {
                    continue;
                }

                progress?.Report(new FitProgress($"Đang thử giảm kích thước {targetW}x{targetH} Q={q}...", attempt, totalAttempts));

                string tmpOut = Path.Combine(runTempDir, $"img_try_{attempt}.jpg");
                SaveJpeg(original, targetW, targetH, q, jpegCodec, tmpOut);

                long outBytes = new FileInfo(tmpOut).Length;
                string cfg = $"{targetW}x{targetH} Q={q}";
                if (outBytes < limitBytes)
                {
                    if (smallestTempPath is not null) TryDeleteFile(smallestTempPath);
                    return new TrialOutcome(true, tmpOut, outBytes, cfg);
                }

                RecordCandidate(tmpOut, cfg);
            }

            if (smallestTempPath is not null)
            {
                return new TrialOutcome(false, smallestTempPath, smallestBytes, smallestConfig);
            }

            return new TrialOutcome(false, null, null, null, FitStatus.CompressorError, "Không tạo được bản thử ảnh hợp lệ.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ArgumentException)
        {
            return new TrialOutcome(false, null, null, null, FitStatus.InvalidOrCorruptFile, "File ảnh bị hỏng hoặc không giải mã được.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new TrialOutcome(false, null, null, null, FitStatus.WriteError, $"Lỗi ghi file tạm khi nén ảnh: {ex.Message}");
        }
        catch (Exception ex)
        {
            return new TrialOutcome(false, null, null, null, FitStatus.CompressorError, $"Lỗi xử lý ảnh: {ex.Message}");
        }
    }

    public static bool IsValidJpegHeader(ReadOnlySpan<byte> bytes)
        => bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF;

    public static bool IsValidPngHeader(ReadOnlySpan<byte> bytes)
        => bytes.Length >= 8 &&
           bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
           bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A;

    private static void ApplyExifOrientation(Image image)
    {
        if (!image.PropertyIdList.Contains(ExifOrientationTagId))
        {
            return;
        }

        PropertyItem? prop = image.GetPropertyItem(ExifOrientationTagId);
        if (prop?.Value is null || prop.Value.Length < 2)
        {
            return;
        }

        ushort orientation = BitConverter.ToUInt16(prop.Value, 0);
        RotateFlipType rotateFlip = orientation switch
        {
            2 => RotateFlipType.RotateNoneFlipX,
            3 => RotateFlipType.Rotate180FlipNone,
            4 => RotateFlipType.Rotate180FlipX,
            5 => RotateFlipType.Rotate90FlipX,
            6 => RotateFlipType.Rotate90FlipNone,
            7 => RotateFlipType.Rotate270FlipX,
            8 => RotateFlipType.Rotate270FlipNone,
            _ => RotateFlipType.RotateNoneFlipNone
        };

        if (rotateFlip != RotateFlipType.RotateNoneFlipNone)
        {
            image.RotateFlip(rotateFlip);
        }
    }

    private static void SaveJpeg(Image source, int width, int height, int quality, ImageCodecInfo codec, string outPath)
    {
        using var bmp = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.White);
            g.DrawImage(source, 0, 0, width, height);
        }

        using var ep = new EncoderParameters(1);
        ep.Param[0] = new EncoderParameter(Encoder.Quality, (long)quality);
        using var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None);
        bmp.Save(fs, codec, ep);
        fs.Flush(flushToDisk: true);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Best effort cleanup for intermediate trial files.
        }
    }
}
