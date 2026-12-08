using System.Drawing;
using System.Drawing.Imaging;
using SizeFit.Compression;

namespace SizeFit.Core;

public sealed record ImageMergeItem(
    string FilePath,
    int FrameIndex,
    int Width,
    int Height,
    string DisplayName,
    string? Note
);

public sealed record ImageMergeResult(
    bool Success,
    string? OutputPath,
    long? OutputBytes,
    int PageCount,
    string Message
);

/// <summary>
/// Merges multiple images (JPG, PNG, BMP, GIF, multi-page TIFF) into one PDF,
/// handling EXIF orientation, transparency, CMYK->sRGB, and qpdf verification.
/// </summary>
public sealed class ImageToPdfService
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff"
    };

    private readonly string? _explicitQpdfPath;

    public ImageToPdfService(string? explicitQpdfPath = null)
    {
        _explicitQpdfPath = explicitQpdfPath;
    }

    public static bool IsSupportedImage(string path)
        => SupportedExtensions.Contains(Path.GetExtension(path));

    public static IReadOnlyList<ImageMergeItem> InspectImageFile(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("Không tìm thấy file ảnh.", path);
        }
        if (!IsSupportedImage(path))
        {
            throw new NotSupportedException($"Định dạng chưa hỗ trợ: {Path.GetExtension(path)}");
        }

        byte[] bytes = File.ReadAllBytes(path);
        using var ms = new MemoryStream(bytes, writable: false);
        using var img = Image.FromStream(ms, useEmbeddedColorManagement: true, validateImageData: true);

        string ext = Path.GetExtension(path).ToLowerInvariant();
        string fileName = Path.GetFileName(path);

        Guid[] dims = img.FrameDimensionsList;
        int frameCount = dims.Length > 0 ? img.GetFrameCount(new FrameDimension(dims[0])) : 1;

        if (ext is ".tif" or ".tiff" && frameCount > 1)
        {
            var list = new List<ImageMergeItem>(frameCount);
            var fd = new FrameDimension(dims[0]);
            for (int f = 0; f < frameCount; f++)
            {
                img.SelectActiveFrame(fd, f);
                list.Add(new ImageMergeItem(
                    path, f, img.Width, img.Height,
                    $"{fileName} (Trang {f + 1}/{frameCount})",
                    $"TIFF trang {f + 1}/{frameCount}"));
            }
            return list;
        }

        PdfImageWriter.ApplyExifOrientation(img);
        string? note = (ext == ".gif" && frameCount > 1) ? "GIF động: lấy khung đầu" : null;
        return
        [
            new ImageMergeItem(path, 0, img.Width, img.Height, fileName, note)
        ];
    }

    public ImageMergeResult BuildPdf(
        IReadOnlyList<ImageMergeItem> items,
        string requestedOutputPath,
        PdfPageSizeMode pageSizeMode,
        double marginMm = 10.0,
        IProgress<FitProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (items.Count == 0)
        {
            return new ImageMergeResult(false, null, null, 0, "Danh sách ảnh đang trống.");
        }

        string? qpdfExe = PdfFit.ResolveQpdfPath(_explicitQpdfPath);
        if (qpdfExe is null)
        {
            return new ImageMergeResult(false, null, null, 0, "Không tìm thấy qpdf.exe đi kèm trong gói ứng dụng.");
        }

        string tempDir = Path.Combine(Path.GetTempPath(), "SizeFit", $"merge-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string rawPdf = Path.Combine(tempDir, "merged_raw.pdf");
            string optPdf = Path.Combine(tempDir, "merged_opt.pdf");

            var pageInputs = items.Select(i => new PdfPageImageInput(i.FilePath, i.FrameIndex)).ToList();
            var writeOpts = new PdfWriteOptions(
                PageSizeMode: pageSizeMode,
                MarginMm: marginMm,
                MaxImageLongSidePx: 2400,
                JpegQuality: 88,
                Grayscale: false
            );

            PdfImageWriter.WriteFromImages(pageInputs, rawPdf, writeOpts, progress, cancellationToken);

            progress?.Report(new FitProgress("Đang tối ưu cấu trúc và kiểm tra file PDF...", items.Count, items.Count));
            var qRes = PdfFit.RunQpdf(qpdfExe,
            [
                "--compress-streams=y",
                "--object-streams=generate",
                rawPdf,
                optPdf
            ], cancellationToken);

            if (qRes.ExitCode is not (0 or 3) || !File.Exists(optPdf))
            {
                return new ImageMergeResult(false, null, null, 0, $"qpdf không tối ưu được PDF (mã lỗi {qRes.ExitCode}).");
            }

            var chk = PdfFit.RunQpdf(qpdfExe, ["--check", optPdf], cancellationToken);
            if (chk.ExitCode is not (0 or 3))
            {
                return new ImageMergeResult(false, null, null, 0, "File PDF tạo ra không vượt qua bước kiểm tra cấu trúc.");
            }

            string finalPath = FitService.MoveTempToExactOrUniquePath(optPdf, requestedOutputPath);
            long finalBytes = new FileInfo(finalPath).Length;
            return new ImageMergeResult(true, finalPath, finalBytes, items.Count, $"Đã ghép {items.Count} ảnh thành PDF.");
        }
        catch (OperationCanceledException)
        {
            return new ImageMergeResult(false, null, null, 0, "Đã hủy thao tác ghép ảnh.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ImageMergeResult(false, null, null, 0, $"Lỗi đọc/ghi file khi ghép PDF: {ex.Message}");
        }
        catch (Exception ex)
        {
            return new ImageMergeResult(false, null, null, 0, $"Lỗi ghép ảnh thành PDF: {ex.Message}");
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
