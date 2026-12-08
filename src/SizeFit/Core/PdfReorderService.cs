using System.Drawing;
using SizeFit.Compression;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace SizeFit.Core;

public sealed record PdfPageOrderSpec(
    int OriginalPageNumber,
    int AddedRotationDegrees = 0
);

public sealed record PdfReorderLoadResult(
    bool Success,
    int PageCount,
    string Message
);

public sealed record PdfReorderSaveResult(
    bool Success,
    string? OutputPath,
    long? OutputBytes,
    int PageCount,
    string Message
);

public sealed record PdfSplitPartInfo(
    string OutputPath,
    int StartPage,
    int EndPage,
    long Bytes,
    bool UnderLimit
);

public sealed record PdfSplitResult(
    bool Success,
    IReadOnlyList<PdfSplitPartInfo> Parts,
    string Message
);

/// <summary>
/// Loads PDF pages with Windows.Data.Pdf for preview thumbnails and reorders/rotates/deletes/splits
/// pages losslessly via qpdf --pages without altering fonts, vectors, or OCR layers.
/// </summary>
public sealed class PdfReorderService
{
    private readonly string? _explicitQpdfPath;

    public PdfReorderService(string? explicitQpdfPath = null)
    {
        _explicitQpdfPath = explicitQpdfPath;
    }

    public PdfReorderLoadResult InspectAndCountPages(string inputPdfPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(inputPdfPath) || !File.Exists(inputPdfPath))
        {
            return new PdfReorderLoadResult(false, 0, "Không tìm thấy file PDF.");
        }

        inputPdfPath = SafetyGuards.NormalizeFullPath(inputPdfPath);

        string? qpdfExe = PdfFit.ResolveQpdfPath(_explicitQpdfPath);
        if (qpdfExe is null)
        {
            return new PdfReorderLoadResult(false, 0, "Không tìm thấy qpdf.exe đi kèm trong gói ứng dụng.");
        }

        var sec = PdfFit.InspectPdfSecurity(qpdfExe, inputPdfPath, cancellationToken);
        if (!sec.IsSafe)
        {
            return new PdfReorderLoadResult(false, 0, sec.ErrorMessage ?? "PDF không thể chỉnh sửa.");
        }

        var np = PdfFit.RunQpdf(qpdfExe, ["--show-npages", inputPdfPath], cancellationToken);
        if (np.ExitCode is not (0 or 3) || !int.TryParse(np.Stdout.Trim(), out int count) || count <= 0)
        {
            return new PdfReorderLoadResult(false, 0, "Không đọc được số trang của file PDF.");
        }

        return new PdfReorderLoadResult(true, count, $"Đã nạp {count} trang.");
    }

    public static IReadOnlyList<int> ParsePageRangeSelection(string expression, int maxPage)
    {
        if (string.IsNullOrWhiteSpace(expression))
        {
            throw new FormatException("Vui lòng nhập dải trang (ví dụ: 1-5, 8, 10-12).");
        }

        var pages = new List<int>();
        string[] tokens = expression.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
        {
            throw new FormatException("Cú pháp dải trang không hợp lệ.");
        }

        foreach (string tok in tokens)
        {
            int dash = tok.IndexOf('-');
            if (dash < 0)
            {
                if (!int.TryParse(tok, out int single) || single < 1 || single > maxPage)
                {
                    throw new FormatException($"Số trang '{tok}' phải nằm trong khoảng 1..{maxPage}.");
                }
                pages.Add(single);
            }
            else
            {
                string left = tok[..dash].Trim();
                string right = tok[(dash + 1)..].Trim();
                if (!int.TryParse(left, out int start) || !int.TryParse(right, out int end) ||
                    start < 1 || start > maxPage || end < 1 || end > maxPage)
                {
                    throw new FormatException($"Khoảng trang '{tok}' không hợp lệ (1..{maxPage}).");
                }
                int step = start <= end ? 1 : -1;
                for (int p = start; p != end + step; p += step)
                {
                    pages.Add(p);
                }
            }
        }

        return pages;
    }

    public static async Task<Bitmap> RenderPageThumbnailAsync(
        string pdfPath,
        int pageNumber1Based,
        uint maxThumbWidth = 140,
        CancellationToken cancellationToken = default)
    {
        pdfPath = SafetyGuards.NormalizeFullPath(pdfPath);
        using var fs = new FileStream(pdfPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var ras = fs.AsRandomAccessStream();
        PdfDocument doc = await PdfDocument.LoadFromStreamAsync(ras).AsTask(cancellationToken);
        uint idx = (uint)Math.Clamp(pageNumber1Based - 1, 0, (int)doc.PageCount - 1);
        using PdfPage page = doc.GetPage(idx);

        var sz = page.Size;
        double ratio = sz.Width > 0 ? sz.Height / sz.Width : 1.414;
        uint w = maxThumbWidth;
        uint h = Math.Max(1, (uint)Math.Round(w * ratio));

        using var outRas = new InMemoryRandomAccessStream();
        var opts = new PdfPageRenderOptions
        {
            DestinationWidth = w,
            DestinationHeight = h,
            BackgroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255)
        };
        await page.RenderToStreamAsync(outRas, opts).AsTask(cancellationToken);

        using Stream s = outRas.AsStreamForRead();
        s.Position = 0;
        using var temp = Image.FromStream(s);
        return new Bitmap(temp);
    }

    public PdfReorderSaveResult SaveReordered(
        string sourcePdfPath,
        IReadOnlyList<PdfPageOrderSpec> orderedPages,
        string? explicitTargetPath = null,
        CancellationToken cancellationToken = default)
    {
        if (orderedPages.Count == 0)
        {
            return new PdfReorderSaveResult(false, null, null, 0, "Phải giữ lại ít nhất 1 trang trong file PDF.");
        }

        sourcePdfPath = SafetyGuards.NormalizeFullPath(sourcePdfPath);

        string? qpdfExe = PdfFit.ResolveQpdfPath(_explicitQpdfPath);
        if (qpdfExe is null)
        {
            return new PdfReorderSaveResult(false, null, null, 0, "Không tìm thấy qpdf.exe đi kèm trong gói ứng dụng.");
        }

        var sec = PdfFit.InspectPdfSecurity(qpdfExe, sourcePdfPath, cancellationToken);
        if (!sec.IsSafe)
        {
            return new PdfReorderSaveResult(false, null, null, 0, sec.ErrorMessage ?? "PDF được bảo vệ hoặc đã ký số.");
        }

        string tempDir = Path.Combine(Path.GetTempPath(), "SizeFit", $"reorder-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string tmpOut = Path.Combine(tempDir, "reordered.pdf");
            string pageList = string.Join(",", orderedPages.Select(p => p.OriginalPageNumber));

            var args = new List<string>
            {
                sourcePdfPath,
                "--pages", ".", pageList, "--"
            };

            // qpdf --rotate applies AFTER page selection, so positions are 1-based output indices.
            foreach (int deg in new[] { 90, 180, 270 })
            {
                var positions = new List<int>();
                for (int i = 0; i < orderedPages.Count; i++)
                {
                    int norm = ((orderedPages[i].AddedRotationDegrees % 360) + 360) % 360;
                    if (norm == deg)
                    {
                        positions.Add(i + 1);
                    }
                }
                if (positions.Count > 0)
                {
                    args.Add($"--rotate=+{deg}:{string.Join(",", positions)}");
                }
            }

            args.Add("--remove-unreferenced-resources=yes");
            args.Add("--compress-streams=y");
            args.Add("--object-streams=generate");
            args.Add(tmpOut);

            var run = PdfFit.RunQpdf(qpdfExe, args, cancellationToken);
            if (run.ExitCode is not (0 or 3) || !File.Exists(tmpOut))
            {
                return new PdfReorderSaveResult(false, null, null, 0,
                    $"qpdf không xuất được file PDF mới (mã lỗi {run.ExitCode}).");
            }

            var chk = PdfFit.RunQpdf(qpdfExe, ["--check", tmpOut], cancellationToken);
            if (chk.ExitCode is not (0 or 3))
            {
                return new PdfReorderSaveResult(false, null, null, 0,
                    "File PDF sau khi sắp xếp trang không đạt kiểm tra cấu trúc.");
            }

            var np = PdfFit.RunQpdf(qpdfExe, ["--show-npages", tmpOut], cancellationToken);
            if (!int.TryParse(np.Stdout.Trim(), out int actualPages) || actualPages != orderedPages.Count)
            {
                return new PdfReorderSaveResult(false, null, null, 0,
                    $"Số trang đầu ra ({np.Stdout.Trim()}) không khớp yêu cầu ({orderedPages.Count}).");
            }

            string finalPath = string.IsNullOrWhiteSpace(explicitTargetPath)
                ? FitService.MoveTempToUniqueDestination(tmpOut, sourcePdfPath, FitFileKind.Pdf, ".pages")
                : FitService.MoveTempToExactOrUniquePath(tmpOut, SafetyGuards.NormalizeFullPath(explicitTargetPath));

            long finalBytes = new FileInfo(finalPath).Length;
            return new PdfReorderSaveResult(true, finalPath, finalBytes, actualPages,
                $"Đã lưu PDF mới với {actualPages} trang.");
        }
        catch (OperationCanceledException)
        {
            return new PdfReorderSaveResult(false, null, null, 0, "Đã hủy thao tác sắp xếp trang.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new PdfReorderSaveResult(false, null, null, 0, $"Lỗi đọc/ghi file: {ex.Message}");
        }
        catch (Exception ex)
        {
            return new PdfReorderSaveResult(false, null, null, 0, $"Lỗi sắp xếp trang PDF: {ex.Message}");
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    /// <summary>
    /// Splits a PDF into contiguous parts where each part is strictly under maxBytesPerPart
    /// (falling back to single-page FitService compression when one page alone exceeds the limit).
    /// </summary>
    public PdfSplitResult SplitPdfByMaxBytes(
        string sourcePdfPath,
        long maxBytesPerPart,
        string outputDirectory,
        IProgress<FitProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (maxBytesPerPart <= 0)
        {
            return new PdfSplitResult(false, [], "Mức dung lượng mỗi phần phải lớn hơn 0 byte.");
        }

        sourcePdfPath = SafetyGuards.NormalizeFullPath(sourcePdfPath);
        string outDir = SafetyGuards.NormalizeFullPath(outputDirectory);
        Directory.CreateDirectory(outDir);

        var load = InspectAndCountPages(sourcePdfPath, cancellationToken);
        if (!load.Success)
        {
            return new PdfSplitResult(false, [], load.Message);
        }

        string? qpdfExe = PdfFit.ResolveQpdfPath(_explicitQpdfPath)!;
        string tempDir = Path.Combine(Path.GetTempPath(), "SizeFit", $"split-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        var parts = new List<PdfSplitPartInfo>();
        string baseName = Path.GetFileNameWithoutExtension(sourcePdfPath);

        try
        {
            int total = load.PageCount;
            int start = 1;
            int partNum = 1;

            while (start <= total)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new FitProgress($"Đang chia phần {partNum} (từ trang {start}/{total})...", start, total));

                int low = start;
                int high = total;
                int bestEnd = start;
                string? bestTmp = null;

                // Binary search largest [start..mid] that fits under maxBytesPerPart.
                while (low <= high)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int mid = low + (high - low) / 2;
                    string probeTmp = Path.Combine(tempDir, $"probe_{partNum}_{mid}.pdf");
                    var run = PdfFit.RunQpdf(qpdfExe,
                    [
                        sourcePdfPath,
                        "--pages", ".", $"{start}-{mid}", "--",
                        "--remove-unreferenced-resources=yes",
                        "--compress-streams=y",
                        "--object-streams=generate",
                        probeTmp
                    ], cancellationToken);

                    if (run.ExitCode is not (0 or 3) || !File.Exists(probeTmp))
                    {
                        if (File.Exists(probeTmp)) File.Delete(probeTmp);
                        return new PdfSplitResult(false, parts, $"qpdf lỗi khi tách trang {start}-{mid}.");
                    }

                    long sz = new FileInfo(probeTmp).Length;
                    if (sz < maxBytesPerPart)
                    {
                        if (bestTmp is not null && File.Exists(bestTmp)) File.Delete(bestTmp);
                        bestTmp = probeTmp;
                        bestEnd = mid;
                        low = mid + 1;
                    }
                    else
                    {
                        if (mid == start && bestTmp is null)
                        {
                            bestTmp = probeTmp;
                            bestEnd = start;
                        }
                        else
                        {
                            File.Delete(probeTmp);
                        }
                        high = mid - 1;
                    }
                }

                if (bestTmp is null || !File.Exists(bestTmp))
                {
                    return new PdfSplitResult(false, parts, "Không tạo được phần tách hợp lệ.");
                }

                // If a single page alone is >= maxBytesPerPart, run PdfFit on that 1-page temp file.
                long partLen = new FileInfo(bestTmp).Length;
                if (partLen >= maxBytesPerPart && bestEnd == start)
                {
                    using var fitSvc = new FitService(_explicitQpdfPath);
                    var fitRes = fitSvc.Run(bestTmp, maxBytesPerPart, cancellationToken: cancellationToken, explicitOutputDirectory: tempDir);
                    if (fitRes.IsSuccess && fitRes.UsableOutputPath is not null && File.Exists(fitRes.UsableOutputPath))
                    {
                        File.Delete(bestTmp);
                        bestTmp = fitRes.UsableOutputPath;
                        partLen = new FileInfo(bestTmp).Length;
                    }
                }

                string targetPath = Path.Combine(outDir, $"{baseName}_phan{partNum}_tr{start}-{bestEnd}.pdf");
                string savedPath = FitService.MoveTempToExactOrUniquePath(bestTmp, targetPath);
                long finalBytes = new FileInfo(savedPath).Length;

                parts.Add(new PdfSplitPartInfo(savedPath, start, bestEnd, finalBytes, finalBytes < maxBytesPerPart));
                start = bestEnd + 1;
                partNum++;
            }

            return new PdfSplitResult(true, parts, $"Đã chia thành {parts.Count} phần trong {outDir}.");
        }
        catch (OperationCanceledException)
        {
            return new PdfSplitResult(false, parts, "Đã hủy thao tác chia nhỏ PDF.");
        }
        catch (Exception ex)
        {
            return new PdfSplitResult(false, parts, $"Lỗi chia nhỏ PDF: {ex.Message}");
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
