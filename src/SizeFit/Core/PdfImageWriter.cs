using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Text;

namespace SizeFit.Core;

public enum PdfPageSizeMode
{
    FitImage,
    A4Portrait,
    A4Landscape
}

public sealed record PdfPageImageInput(
    string SourcePath,
    int FrameIndex = 0
);

public sealed record PdfWriteOptions(
    PdfPageSizeMode PageSizeMode = PdfPageSizeMode.A4Portrait,
    double MarginMm = 10.0,
    int MaxImageLongSidePx = 2200,
    int JpegQuality = 88,
    bool Grayscale = false
);

/// <summary>
/// Builds a valid PDF document from images or pre-encoded JPEG page frames.
/// Handles EXIF orientation, transparency white-flattening, CMYK->sRGB conversion, and multi-frame TIFFs.
/// </summary>
public static class PdfImageWriter
{
    private const int ExifOrientationTagId = 0x0112;
    private const double PtPerMm = 72.0 / 25.4;

    public static void WriteFromImages(
        IReadOnlyList<PdfPageImageInput> inputs,
        string outputPdfPath,
        PdfWriteOptions options,
        IProgress<FitProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (inputs.Count == 0)
        {
            throw new ArgumentException("Cần ít nhất 1 ảnh để tạo file PDF.");
        }

        ImageCodecInfo jpegCodec = ImageCodecInfo
            .GetImageEncoders()
            .FirstOrDefault(c => string.Equals(c.MimeType, "image/jpeg", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Không tìm thấy bộ mã hóa JPEG của Windows.");

        var frames = new List<(byte[] JpegBytes, int PixelW, int PixelH)>(inputs.Count);

        for (int i = 0; i < inputs.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new FitProgress($"Đang xử lý ảnh {i + 1}/{inputs.Count}...", i + 1, inputs.Count));

            var item = inputs[i];
            string srcPath = SafetyGuards.NormalizeFullPath(item.SourcePath);
            if (new FileInfo(srcPath).Length > SafetyGuards.MaxInputFileBytes)
            {
                throw new InvalidDataException($"File ảnh vượt quá giới hạn 512 MB: {Path.GetFileName(srcPath)}");
            }
            byte[] raw = File.ReadAllBytes(srcPath);
            using var ms = new MemoryStream(raw, writable: false);
            using var img = Image.FromStream(ms, useEmbeddedColorManagement: true, validateImageData: true);

            if (item.FrameIndex > 0)
            {
                var dim = new FrameDimension(img.FrameDimensionsList[0]);
                int count = img.GetFrameCount(dim);
                if (item.FrameIndex < count)
                {
                    img.SelectActiveFrame(dim, item.FrameIndex);
                }
            }

            // Apply EXIF orientation only for frame 0 when present before measuring dimensions.
            if (item.FrameIndex == 0)
            {
                ApplyExifOrientation(img);
            }

            int w = img.Width;
            int h = img.Height;
            if (!SafetyGuards.IsSafeImageDimensions(w, h))
            {
                throw new InvalidDataException($"Kích thước ảnh vượt ngưỡng an toàn (100 MP): {Path.GetFileName(srcPath)}");
            }
            int maxSide = Math.Max(w, h);
            double scale = (options.MaxImageLongSidePx > 0 && maxSide > options.MaxImageLongSidePx)
                ? (double)options.MaxImageLongSidePx / maxSide
                : 1.0;
            int nw = Math.Max(1, (int)Math.Round(w * scale));
            int nh = Math.Max(1, (int)Math.Round(h * scale));

            byte[] jpgBytes = EncodeRgbJpeg(img, nw, nh, options.JpegQuality, options.Grayscale, jpegCodec);
            frames.Add((jpgBytes, nw, nh));
        }

        WriteFromEncodedJpegs(frames, outputPdfPath, options.PageSizeMode, options.MarginMm, cancellationToken);
    }

    public static void WriteFromEncodedJpegs(
        IReadOnlyList<(byte[] JpegBytes, int PixelW, int PixelH)> frames,
        string outputPdfPath,
        PdfPageSizeMode pageSizeMode,
        double marginMm,
        CancellationToken cancellationToken = default)
    {
        if (frames.Count == 0)
        {
            throw new ArgumentException("Không có trang nào để ghi PDF.");
        }

        double marginPt = Math.Max(0, marginMm) * PtPerMm;
        var objects = new List<(int Id, byte[] Body)>();
        var pageIds = new List<int>(frames.Count);
        int nextId = 3;
        var pageObjects = new List<(int Id, byte[] Body)>(frames.Count * 3);

        foreach (var (jpgBytes, pw, ph) in frames)
        {
            cancellationToken.ThrowIfCancellationRequested();

            int imgId = nextId++;
            int cntId = nextId++;
            int pageId = nextId++;
            pageIds.Add(pageId);

            using (var imgMs = new MemoryStream())
            {
                string header = string.Format(CultureInfo.InvariantCulture,
                    "<< /Type /XObject /Subtype /Image /Width {0} /Height {1} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {2} >>\nstream\n",
                    pw, ph, jpgBytes.Length);
                byte[] headerBytes = Encoding.ASCII.GetBytes(header);
                imgMs.Write(headerBytes, 0, headerBytes.Length);
                imgMs.Write(jpgBytes, 0, jpgBytes.Length);
                byte[] endBytes = Encoding.ASCII.GetBytes("\nendstream");
                imgMs.Write(endBytes, 0, endBytes.Length);
                pageObjects.Add((imgId, imgMs.ToArray()));
            }

            (double pageW, double pageH) = pageSizeMode switch
            {
                PdfPageSizeMode.A4Portrait => (595.28, 841.89),
                PdfPageSizeMode.A4Landscape => (841.89, 595.28),
                _ => (Math.Max(72.0, pw * 72.0 / 150.0 + 2 * marginPt),
                      Math.Max(72.0, ph * 72.0 / 150.0 + 2 * marginPt))
            };

            double availW = Math.Max(10.0, pageW - 2 * marginPt);
            double availH = Math.Max(10.0, pageH - 2 * marginPt);
            double fitScale = Math.Min(availW / pw, availH / ph);
            double drawW = pw * fitScale;
            double drawH = ph * fitScale;
            double offsetX = (pageW - drawW) / 2.0;
            double offsetY = (pageH - drawH) / 2.0;

            string contentStr = string.Format(CultureInfo.InvariantCulture,
                "q {0:0.###} 0 0 {1:0.###} {2:0.###} {3:0.###} cm /Im1 Do Q\n",
                drawW, drawH, offsetX, offsetY);
            byte[] contentBytes = Encoding.ASCII.GetBytes(contentStr);
            byte[] contentDict = Encoding.ASCII.GetBytes(
                $"<< /Length {contentBytes.Length} >>\nstream\n{contentStr}\nendstream");
            pageObjects.Add((cntId, contentDict));

            string pageDict = string.Format(CultureInfo.InvariantCulture,
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {0:0.##} {1:0.##}] /Resources << /XObject << /Im1 {2} 0 R >> >> /Contents {3} 0 R >>",
                pageW, pageH, imgId, cntId);
            pageObjects.Add((pageId, Encoding.ASCII.GetBytes(pageDict)));
        }

        string kids = string.Join(" ", pageIds.Select(id => $"{id} 0 R"));
        objects.Add((1, Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R >>")));
        objects.Add((2, Encoding.ASCII.GetBytes($"<< /Type /Pages /Kids [{kids}] /Count {pageIds.Count} >>")));
        objects.AddRange(pageObjects);

        WritePdfFile(outputPdfPath, objects);
    }

    public static byte[] EncodeRgbJpeg(
        Image source,
        int width,
        int height,
        int quality,
        bool grayscale,
        ImageCodecInfo jpegCodec)
    {
        using var bmp = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.White);

            if (grayscale)
            {
                var cm = new ColorMatrix(new float[][]
                {
                    [0.299f, 0.299f, 0.299f, 0, 0],
                    [0.587f, 0.587f, 0.587f, 0, 0],
                    [0.114f, 0.114f, 0.114f, 0, 0],
                    [0,      0,      0,      1, 0],
                    [0,      0,      0,      0, 1]
                });
                using var ia = new ImageAttributes();
                ia.SetColorMatrix(cm);
                g.DrawImage(source, new Rectangle(0, 0, width, height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, ia);
            }
            else
            {
                g.DrawImage(source, 0, 0, width, height);
            }
        }

        using var ep = new EncoderParameters(1);
        ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
        using var outMs = new MemoryStream();
        bmp.Save(outMs, jpegCodec, ep);
        return outMs.ToArray();
    }

    public static void ApplyExifOrientation(Image image)
    {
        if (!image.PropertyIdList.Contains(ExifOrientationTagId)) return;
        PropertyItem? prop = image.GetPropertyItem(ExifOrientationTagId);
        if (prop?.Value is null || prop.Value.Length < 2) return;

        ushort orientation = BitConverter.ToUInt16(prop.Value, 0);
        RotateFlipType rf = orientation switch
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
        if (rf != RotateFlipType.RotateNoneFlipNone)
        {
            image.RotateFlip(rf);
        }
    }

    private static void WritePdfFile(string outPath, List<(int Id, byte[] Body)> objects)
    {
        using var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None);
        byte[] header = [0x25, 0x50, 0x44, 0x46, 0x2D, 0x31, 0x2E, 0x35, 0x0A, 0x25, 0xE2, 0xE3, 0xCF, 0xD3, 0x0A];
        fs.Write(header, 0, header.Length);

        var offsets = new Dictionary<int, long>(objects.Count);
        foreach (var (id, body) in objects.OrderBy(o => o.Id))
        {
            offsets[id] = fs.Position;
            byte[] prefix = Encoding.ASCII.GetBytes($"{id} 0 obj\n");
            fs.Write(prefix, 0, prefix.Length);
            fs.Write(body, 0, body.Length);
            byte[] suffix = Encoding.ASCII.GetBytes("\nendobj\n");
            fs.Write(suffix, 0, suffix.Length);
        }

        long xrefPos = fs.Position;
        int count = objects.Count + 1;
        var xref = new StringBuilder();
        xref.Append($"xref\n0 {count}\n0000000000 65535 f \n");
        for (int id = 1; id < count; id++)
        {
            xref.Append($"{offsets[id]:D10} 00000 n \n");
        }
        xref.Append($"trailer\n<< /Size {count} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");
        byte[] xrefBytes = Encoding.ASCII.GetBytes(xref.ToString());
        fs.Write(xrefBytes, 0, xrefBytes.Length);
        fs.Flush(flushToDisk: true);
    }
}
