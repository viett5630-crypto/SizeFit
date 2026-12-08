using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SizeFit.Core;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace SizeFit.Compression;

/// <summary>
/// Compresses a PDF from the original file using local qpdf and Windows Imaging:
/// 1) lossless stream/object + unreferenced-resource optimization,
/// 2) qpdf --optimize-images,
/// 3) embedded image downsampling (DCTDecode + safe FlateDecode, preserves fonts/OCR),
/// 4) embedded image grayscale conversion (preserves fonts/OCR),
/// 5) optional user-confirmed page rasterization via Windows.Data.Pdf.
/// </summary>
public sealed class PdfFit
{
    private static readonly int[] QpdfOptimizeQualities = [80, 65, 50, 38];

    private static readonly (int MaxDim, int Quality)[] ColorDownsampleSteps =
    [
        (1800, 72),
        (1500, 65),
        (1300, 60),
        (1100, 55),
        (950, 50),
        (800, 42),
        (650, 35),
        (520, 30),
        (420, 26),
    ];

    private static readonly (int MaxDim, int Quality)[] GrayDownsampleSteps =
    [
        (650, 32),
        (520, 28),
        (420, 24),
    ];

    private static readonly (int MaxDim, int Quality, bool Grayscale)[] RasterSteps =
    [
        (1200, 65, false),
        (960, 55, false),
        (800, 45, false),
        (640, 35, false),
        (520, 28, false),
        (640, 32, true),
        (500, 26, true),
    ];

    private readonly string? _explicitQpdfPath;

    public PdfFit(string? explicitQpdfPath = null)
    {
        _explicitQpdfPath = explicitQpdfPath;
    }

    public sealed record TrialOutcome(
        bool ReachedLimit,
        string? BestTempPath,
        long? BestBytes,
        string? ConfigUsed,
        FitStatus? ErrorStatus = null,
        string? ErrorMessage = null,
        bool IsRasterized = false
    );

    public sealed record PdfSecurityCheckResult(
        bool IsSafe,
        FitStatus? ErrorStatus,
        string? ErrorMessage,
        string? JsonOutput = null
    );

    public static string? ResolveQpdfPath(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath) && File.Exists(explicitPath))
        {
            return explicitPath;
        }

        string baseDir = AppContext.BaseDirectory;
        string[] candidates =
        [
            Path.Combine(baseDir, "qpdf", "qpdf.exe"),
            Path.Combine(baseDir, "qpdf.exe"),
            Path.Combine(baseDir, "tools", "qpdf-12.4.3-mingw64", "bin", "qpdf.exe"),
        ];

        foreach (string c in candidates)
        {
            if (File.Exists(c)) return c;
        }

        var dir = new DirectoryInfo(baseDir);
        for (int i = 0; i < 6 && dir is not null; i++)
        {
            string probe = Path.Combine(dir.FullName, "tools", "qpdf-12.4.3-mingw64", "bin", "qpdf.exe");
            if (File.Exists(probe)) return probe;
            dir = dir.Parent;
        }

        return null;
    }

    public static bool IsValidPdfHeader(string inputPath)
    {
        byte[] buf = new byte[1024];
        using var fs = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        int read = fs.Read(buf, 0, buf.Length);
        if (read < 5) return false;
        string head = Encoding.ASCII.GetString(buf, 0, read);
        return head.Contains("%PDF-", StringComparison.Ordinal);
    }

    public static PdfSecurityCheckResult InspectPdfSecurity(
        string qpdfExe,
        string inputPath,
        CancellationToken cancellationToken)
    {
        inputPath = SafetyGuards.NormalizeFullPath(inputPath);
        try
        {
            if (new FileInfo(inputPath).Length > SafetyGuards.MaxInputFileBytes)
            {
                return new PdfSecurityCheckResult(false, FitStatus.InvalidOrCorruptFile,
                    "File PDF vượt quá giới hạn an toàn 512 MB.");
            }
            if (!IsValidPdfHeader(inputPath))
            {
                return new PdfSecurityCheckResult(false, FitStatus.InvalidOrCorruptFile,
                    "File không đúng định dạng PDF hợp lệ hoặc đã bị hỏng.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new PdfSecurityCheckResult(false, FitStatus.ReadError,
                $"Không đọc được file PDF: {ex.Message}");
        }

        var inspectRes = RunQpdf(qpdfExe, ["--json", inputPath], cancellationToken);
        if (inspectRes.ExitCode is not (0 or 3))
        {
            string err = inspectRes.Stderr;
            if (err.Contains("password", StringComparison.OrdinalIgnoreCase) ||
                err.Contains("encrypted", StringComparison.OrdinalIgnoreCase))
            {
                return new PdfSecurityCheckResult(false, FitStatus.ProtectedPdf,
                    "PDF được bảo vệ bằng mật khẩu. Cần gỡ mật khẩu trước khi xử lý.");
            }
            return new PdfSecurityCheckResult(false, FitStatus.InvalidOrCorruptFile,
                $"Không mở được file PDF (mã lỗi qpdf {inspectRes.ExitCode}): {FirstLine(err)}");
        }

        var (errorStatus, errorMessage) = CheckProtectedOrSignedPdfFailClosed(inspectRes.Stdout);
        if (errorStatus is not null)
        {
            return new PdfSecurityCheckResult(false, errorStatus, errorMessage);
        }

        return new PdfSecurityCheckResult(true, null, null, inspectRes.Stdout);
    }

    public TrialOutcome CompressToFit(
        string inputPath,
        long limitBytes,
        string runTempDir,
        IProgress<FitProgress>? progress,
        CancellationToken cancellationToken,
        bool rasterFallbackOnly = false)
    {
        string? qpdfExe = ResolveQpdfPath(_explicitQpdfPath);
        if (qpdfExe is null)
        {
            return new TrialOutcome(false, null, null, null, FitStatus.CompressorError,
                "Không tìm thấy qpdf.exe đi kèm trong gói ứng dụng.");
        }

        progress?.Report(new FitProgress("Đang kiểm tra cấu trúc và bảo mật PDF..."));
        inputPath = SafetyGuards.NormalizeFullPath(inputPath);
        var sec = InspectPdfSecurity(qpdfExe, inputPath, cancellationToken);
        if (!sec.IsSafe)
        {
            return new TrialOutcome(false, null, null, null, sec.ErrorStatus, sec.ErrorMessage);
        }

        if (rasterFallbackOnly)
        {
            return RunRasterizeFallback(qpdfExe, inputPath, limitBytes, runTempDir, progress, cancellationToken);
        }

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

        int totalSteps = 1 + QpdfOptimizeQualities.Length + ColorDownsampleSteps.Length + GrayDownsampleSteps.Length;
        int step = 0;

        // Tier 1: Lossless stream/object + unreferenced resource cleanup.
        cancellationToken.ThrowIfCancellationRequested();
        step++;
        progress?.Report(new FitProgress("Đang tối ưu cấu trúc PDF (không giảm chất lượng ảnh)...", step, totalSteps));

        string tier1Out = Path.Combine(runTempDir, "pdf_try_struct.pdf");
        var t1Res = RunQpdf(qpdfExe,
        [
            inputPath,
            "--pages", ".", "1-z", "--",
            "--remove-unreferenced-resources=yes",
            "--compress-streams=y",
            "--decode-level=generalized",
            "--recompress-flate",
            "--compression-level=9",
            "--object-streams=generate",
            "--coalesce-contents",
            tier1Out
        ], cancellationToken);

        if (t1Res.ExitCode is not (0 or 3) || !File.Exists(tier1Out))
        {
            TryDeleteFile(tier1Out);
            t1Res = RunQpdf(qpdfExe,
            [
                "--compress-streams=y",
                "--decode-level=generalized",
                "--recompress-flate",
                "--compression-level=9",
                "--object-streams=generate",
                "--coalesce-contents",
                inputPath,
                tier1Out
            ], cancellationToken);
        }

        if (t1Res.ExitCode is 0 or 3 && File.Exists(tier1Out))
        {
            long len = new FileInfo(tier1Out).Length;
            if (len < limitBytes)
            {
                return new TrialOutcome(true, tier1Out, len, "qpdf-struct-flate");
            }
            RecordCandidate(tier1Out, "qpdf-struct-flate");
        }
        else
        {
            TryDeleteFile(tier1Out);
        }

        // Tier 2: qpdf --optimize-images at decreasing JPEG qualities (preserves original pixel count).
        foreach (int q in QpdfOptimizeQualities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            step++;
            progress?.Report(new FitProgress($"Đang nén ảnh gốc trong PDF (Q={q})...", step, totalSteps));

            string tier2Out = Path.Combine(runTempDir, $"pdf_try_q{q}.pdf");
            var t2Res = RunQpdf(qpdfExe,
            [
                "--compress-streams=y",
                "--decode-level=generalized",
                "--recompress-flate",
                "--compression-level=9",
                "--object-streams=generate",
                "--coalesce-contents",
                "--optimize-images",
                $"--jpeg-quality={q}",
                inputPath,
                tier2Out
            ], cancellationToken);

            if (t2Res.ExitCode is 0 or 3 && File.Exists(tier2Out))
            {
                long len = new FileInfo(tier2Out).Length;
                if (len < limitBytes)
                {
                    if (smallestTempPath is not null) TryDeleteFile(smallestTempPath);
                    return new TrialOutcome(true, tier2Out, len, $"qpdf-optimg-q{q}");
                }
                RecordCandidate(tier2Out, $"qpdf-optimg-q{q}");
            }
            else
            {
                TryDeleteFile(tier2Out);
            }
        }

        // Tier 3 & 4: Downsample eligible embedded images (preserving fonts, vectors, and OCR).
        string streamDir = Path.Combine(runTempDir, "streams");
        Directory.CreateDirectory(streamDir);
        string streamPrefix = Path.Combine(streamDir, "obj");

        var exportRes = RunQpdf(qpdfExe,
        [
            "--json",
            "--json-stream-data=file",
            $"--json-stream-prefix={streamPrefix}",
            inputPath
        ], cancellationToken);

        if (exportRes.ExitCode is 0 or 3 && !string.IsNullOrWhiteSpace(exportRes.Stdout))
        {
            var imageEntries = ExtractEligibleImages(exportRes.Stdout);
            if (imageEntries.Count > 0)
            {
                ImageCodecInfo? jpegCodec = ImageCodecInfo
                    .GetImageEncoders()
                    .FirstOrDefault(c => string.Equals(c.MimeType, "image/jpeg", StringComparison.OrdinalIgnoreCase));

                if (jpegCodec is not null)
                {
                    // Tier 3: Color embedded image downsampling (ladder down to 420px / Q26)
                    foreach (var (maxDim, q) in ColorDownsampleSteps)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        step++;
                        progress?.Report(new FitProgress($"Đang giảm độ phân giải ảnh màu trong PDF ({maxDim}px, Q={q})...", step, totalSteps));

                        string? patchPath = BuildDownsamplePatch(
                            imageEntries, streamDir, maxDim, q, grayscale: false, jpegCodec, cancellationToken);
                        if (patchPath is null) continue;

                        string tier3Out = Path.Combine(runTempDir, $"pdf_try_ds_{maxDim}_q{q}.pdf");
                        var t3Res = RunQpdf(qpdfExe,
                        [
                            inputPath,
                            $"--update-from-json={patchPath}",
                            "--compress-streams=y",
                            "--recompress-flate",
                            "--compression-level=9",
                            "--object-streams=generate",
                            "--coalesce-contents",
                            tier3Out
                        ], cancellationToken);

                        if (t3Res.ExitCode is 0 or 3 && File.Exists(tier3Out))
                        {
                            long len = new FileInfo(tier3Out).Length;
                            string cfg = $"downsample-{maxDim}px-q{q}";
                            if (len < limitBytes)
                            {
                                if (smallestTempPath is not null) TryDeleteFile(smallestTempPath);
                                return new TrialOutcome(true, tier3Out, len, cfg);
                            }
                            RecordCandidate(tier3Out, cfg);
                        }
                        else
                        {
                            TryDeleteFile(tier3Out);
                        }
                    }

                    // Tier 4: Grayscale embedded image conversion (keeps all fonts, vectors, and OCR)
                    foreach (var (maxDim, q) in GrayDownsampleSteps)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        step++;
                        progress?.Report(new FitProgress($"Đang thử ảnh xám trong PDF giữ nguyên chữ ({maxDim}px, Q={q})...", step, totalSteps));

                        string? patchPath = BuildDownsamplePatch(
                            imageEntries, streamDir, maxDim, q, grayscale: true, jpegCodec, cancellationToken);
                        if (patchPath is null) continue;

                        string tier4Out = Path.Combine(runTempDir, $"pdf_try_gray_{maxDim}_q{q}.pdf");
                        var t4Res = RunQpdf(qpdfExe,
                        [
                            inputPath,
                            $"--update-from-json={patchPath}",
                            "--compress-streams=y",
                            "--recompress-flate",
                            "--compression-level=9",
                            "--object-streams=generate",
                            "--coalesce-contents",
                            tier4Out
                        ], cancellationToken);

                        if (t4Res.ExitCode is 0 or 3 && File.Exists(tier4Out))
                        {
                            long len = new FileInfo(tier4Out).Length;
                            string cfg = $"grayscale-{maxDim}px-q{q}";
                            if (len < limitBytes)
                            {
                                if (smallestTempPath is not null) TryDeleteFile(smallestTempPath);
                                return new TrialOutcome(true, tier4Out, len, cfg);
                            }
                            RecordCandidate(tier4Out, cfg);
                        }
                        else
                        {
                            TryDeleteFile(tier4Out);
                        }
                    }
                }
            }
        }

        if (smallestTempPath is not null && File.Exists(smallestTempPath))
        {
            return new TrialOutcome(false, smallestTempPath, smallestBytes, smallestConfig);
        }

        return new TrialOutcome(false, null, null, null, FitStatus.CompressorError,
            "qpdf không tạo được file đầu ra hợp lệ.");
    }

    private TrialOutcome RunRasterizeFallback(
        string qpdfExe,
        string inputPath,
        long limitBytes,
        string runTempDir,
        IProgress<FitProgress>? progress,
        CancellationToken cancellationToken)
    {
        try
        {
            using var fs = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var ras = fs.AsRandomAccessStream();
            PdfDocument pdfDoc = PdfDocument.LoadFromStreamAsync(ras).AsTask(cancellationToken).GetAwaiter().GetResult();
            uint pageCount = pdfDoc.PageCount;
            if (pageCount == 0)
            {
                return new TrialOutcome(false, null, null, null, FitStatus.InvalidOrCorruptFile, "PDF không có trang nào.");
            }

            ImageCodecInfo? jpegCodec = ImageCodecInfo
                .GetImageEncoders()
                .FirstOrDefault(c => string.Equals(c.MimeType, "image/jpeg", StringComparison.OrdinalIgnoreCase));
            if (jpegCodec is null)
            {
                return new TrialOutcome(false, null, null, null, FitStatus.CompressorError, "Không tìm thấy bộ mã hóa JPEG.");
            }

            string? smallestPath = null;
            long smallestBytes = long.MaxValue;
            string? smallestCfg = null;

            for (int stepIdx = 0; stepIdx < RasterSteps.Length; stepIdx++)
            {
                var (maxDim, quality, grayscale) = RasterSteps[stepIdx];
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new FitProgress(
                    $"Đang chuyển trang thành ảnh ({maxDim}px, Q={quality}{(grayscale ? ", xám" : "")})...",
                    stepIdx + 1, RasterSteps.Length));

                var frames = new List<(byte[] JpegBytes, int PixelW, int PixelH)>((int)pageCount);
                for (uint p = 0; p < pageCount; p++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    using PdfPage page = pdfDoc.GetPage(p);
                    var size = page.Size;
                    double maxPt = Math.Max(size.Width, size.Height);
                    double scale = maxPt > 0 ? maxDim / maxPt : 1.0;
                    uint destW = Math.Max(1, (uint)Math.Round(size.Width * scale));
                    uint destH = Math.Max(1, (uint)Math.Round(size.Height * scale));

                    using var memRas = new InMemoryRandomAccessStream();
                    var renderOpts = new PdfPageRenderOptions
                    {
                        DestinationWidth = destW,
                        DestinationHeight = destH,
                        BackgroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255)
                    };
                    page.RenderToStreamAsync(memRas, renderOpts).AsTask(cancellationToken).GetAwaiter().GetResult();

                    using Stream netStream = memRas.AsStreamForRead();
                    netStream.Position = 0;
                    using var renderedImg = Image.FromStream(netStream);
                    byte[] jpg = PdfImageWriter.EncodeRgbJpeg(
                        renderedImg, renderedImg.Width, renderedImg.Height, quality, grayscale, jpegCodec);
                    frames.Add((jpg, renderedImg.Width, renderedImg.Height));
                }

                string rawPdf = Path.Combine(runTempDir, $"raster_raw_{stepIdx}.pdf");
                string optPdf = Path.Combine(runTempDir, $"raster_opt_{stepIdx}.pdf");
                PdfImageWriter.WriteFromEncodedJpegs(frames, rawPdf, PdfPageSizeMode.FitImage, 0, cancellationToken);

                var qRes = RunQpdf(qpdfExe,
                [
                    "--compress-streams=y",
                    "--object-streams=generate",
                    rawPdf,
                    optPdf
                ], cancellationToken);
                TryDeleteFile(rawPdf);

                if (qRes.ExitCode is 0 or 3 && File.Exists(optPdf))
                {
                    long len = new FileInfo(optPdf).Length;
                    string cfg = $"raster-{maxDim}px-q{quality}{(grayscale ? "-gray" : "")}";
                    if (len < limitBytes)
                    {
                        if (smallestPath is not null) TryDeleteFile(smallestPath);
                        return new TrialOutcome(true, optPdf, len, cfg, IsRasterized: true);
                    }

                    if (len < smallestBytes)
                    {
                        if (smallestPath is not null) TryDeleteFile(smallestPath);
                        smallestPath = optPdf;
                        smallestBytes = len;
                        smallestCfg = cfg;
                    }
                    else
                    {
                        TryDeleteFile(optPdf);
                    }
                }
                else
                {
                    TryDeleteFile(optPdf);
                }
            }

            if (smallestPath is not null)
            {
                return new TrialOutcome(false, smallestPath, smallestBytes, smallestCfg, IsRasterized: true);
            }

            return new TrialOutcome(false, null, null, null, FitStatus.CompressorError,
                "Không thể tạo file PDF sau khi chuyển trang thành ảnh.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new TrialOutcome(false, null, null, null, FitStatus.CompressorError,
                $"Lỗi khi chuyển trang PDF thành ảnh: {ex.Message}");
        }
    }

    private enum ImageStreamKind
    {
        DctJpeg,
        RawRgbFlate,
        RawGrayFlate
    }

    private sealed record EmbeddedImageEntry(
        string ObjectKey,
        string DataFile,
        JsonObject Dict,
        ImageStreamKind Kind,
        int Width,
        int Height
    );

    private static (FitStatus? Status, string? Message) CheckProtectedOrSignedPdfFailClosed(string jsonText)
    {
        if (string.IsNullOrWhiteSpace(jsonText))
        {
            return (FitStatus.InvalidOrCorruptFile, "Không đọc được cấu trúc JSON của PDF.");
        }

        try
        {
            JsonNode? root = JsonNode.Parse(jsonText);
            if (root is null)
            {
                return (FitStatus.InvalidOrCorruptFile, "Cấu trúc JSON của PDF trống hoặc không hợp lệ.");
            }

            if (root["encrypt"]?["encrypted"]?.GetValue<bool>() == true)
            {
                return (FitStatus.ProtectedPdf, "File PDF đang được mã hóa hoặc bảo vệ bằng mật khẩu.");
            }

            JsonObject? objects = root["qpdf"]?[1]?.AsObject();
            if (objects is null)
            {
                return (FitStatus.InvalidOrCorruptFile, "Không đọc được danh sách đối tượng PDF.");
            }

            foreach (var kv in objects)
            {
                JsonNode? dict = kv.Value?["value"] ?? kv.Value?["stream"]?["dict"];
                if (dict is not JsonObject objDict) continue;

                string? type = objDict["/Type"]?.GetValue<string>();
                if (string.Equals(type, "/Sig", StringComparison.Ordinal))
                {
                    return (FitStatus.ProtectedPdf, "File PDF đã được ký số; sửa/nén lại sẽ làm hỏng chữ ký số.");
                }

                if (objDict.ContainsKey("/ByteRange"))
                {
                    return (FitStatus.ProtectedPdf, "File PDF chứa chữ ký số (ByteRange); không thể sửa hoặc nén lại.");
                }

                string? ft = objDict["/FT"]?.GetValue<string>();
                if (string.Equals(ft, "/Sig", StringComparison.Ordinal) && objDict.ContainsKey("/V"))
                {
                    return (FitStatus.ProtectedPdf, "File PDF có trường chữ ký đã ký; không thể sửa hoặc nén lại.");
                }
            }

            return (null, null);
        }
        catch (Exception ex)
        {
            return (FitStatus.InvalidOrCorruptFile, $"Không phân tích được cấu trúc PDF để kiểm tra bảo mật: {ex.Message}");
        }
    }

    private static List<EmbeddedImageEntry> ExtractEligibleImages(string jsonText)
    {
        var list = new List<EmbeddedImageEntry>();
        try
        {
            JsonNode? root = JsonNode.Parse(jsonText);
            JsonObject? objects = root?["qpdf"]?[1]?.AsObject();
            if (objects is null) return list;

            foreach (var kv in objects)
            {
                if (!kv.Key.StartsWith("obj:", StringComparison.Ordinal)) continue;
                JsonObject? stream = kv.Value?["stream"]?.AsObject();
                if (stream is null) continue;

                string? dataFile = stream["datafile"]?.GetValue<string>();
                JsonObject? dict = stream["dict"]?.AsObject();
                if (string.IsNullOrWhiteSpace(dataFile) || dict is null || !File.Exists(dataFile)) continue;

                if (!string.Equals(dict["/Subtype"]?.GetValue<string>(), "/Image", StringComparison.Ordinal)) continue;
                if (dict.ContainsKey("/SMask") || dict.ContainsKey("/Mask")) continue;
                if (dict["/ImageMask"] is JsonValue imVal && imVal.TryGetValue<bool>(out bool isMask) && isMask) continue;

                // Only rewrite safe DeviceRGB or DeviceGray images (skip CMYK/ICCBased/Indexed to avoid color corruption).
                string? cs = dict["/ColorSpace"]?.GetValue<string>();
                if (cs is not ("/DeviceRGB" or "/DeviceGray")) continue;

                int? bpc = dict["/BitsPerComponent"]?.GetValue<int>();
                if (bpc != 8) continue;

                int? w = dict["/Width"]?.GetValue<int>();
                int? h = dict["/Height"]?.GetValue<int>();
                if (w is null || h is null || !SafetyGuards.IsSafeImageDimensions(w.Value, h.Value)) continue;

                string? singleFilter = GetSingleFilterName(dict["/Filter"]);
                if (string.Equals(singleFilter, "/DCTDecode", StringComparison.Ordinal))
                {
                    list.Add(new EmbeddedImageEntry(kv.Key, dataFile, dict, ImageStreamKind.DctJpeg, w.Value, h.Value));
                }
                else if ((singleFilter is null || string.Equals(singleFilter, "/FlateDecode", StringComparison.Ordinal)) &&
                         !dict.ContainsKey("/DecodeParms"))
                {
                    long rawLen = new FileInfo(dataFile).Length;
                    long expectedRgb = (long)w.Value * h.Value * 3L;
                    long expectedGray = (long)w.Value * h.Value;
                    if (cs == "/DeviceRGB" && rawLen == expectedRgb)
                    {
                        list.Add(new EmbeddedImageEntry(kv.Key, dataFile, dict, ImageStreamKind.RawRgbFlate, w.Value, h.Value));
                    }
                    else if (cs == "/DeviceGray" && rawLen == expectedGray)
                    {
                        list.Add(new EmbeddedImageEntry(kv.Key, dataFile, dict, ImageStreamKind.RawGrayFlate, w.Value, h.Value));
                    }
                }
            }
        }
        catch
        {
            // Keep safe subset parsed so far.
        }
        return list;
    }

    private static string? GetSingleFilterName(JsonNode? filterNode)
    {
        if (filterNode is null) return null;
        if (filterNode is JsonValue val && val.TryGetValue<string>(out string? s)) return s;
        if (filterNode is JsonArray arr && arr.Count == 1 && arr[0] is JsonValue item &&
            item.TryGetValue<string>(out string? s0))
        {
            return s0;
        }
        return "__UNSUPPORTED__";
    }

    private static string? BuildDownsamplePatch(
        List<EmbeddedImageEntry> entries,
        string streamDir,
        int maxDim,
        int quality,
        bool grayscale,
        ImageCodecInfo jpegCodec,
        CancellationToken cancellationToken)
    {
        var patchObjects = new JsonObject();
        int changed = 0;

        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                long origStreamLen = new FileInfo(entry.DataFile).Length;
                string newImgPath = Path.Combine(streamDir,
                    $"{Path.GetFileName(entry.DataFile)}_{maxDim}_{quality}_{(grayscale ? "g" : "c")}.jpg");

                using Image decoded = DecodeEntryImage(entry);
                int w = decoded.Width;
                int h = decoded.Height;
                if (!SafetyGuards.IsSafeImageDimensions(w, h)) continue;

                int maxSide = Math.Max(w, h);
                double scale = maxSide > maxDim ? (double)maxDim / maxSide : 1.0;
                int nw = Math.Max(1, (int)Math.Round(w * scale));
                int nh = Math.Max(1, (int)Math.Round(h * scale));

                byte[] jpgBytes = PdfImageWriter.EncodeRgbJpeg(decoded, nw, nh, quality, grayscale, jpegCodec);
                if (jpgBytes.Length >= origStreamLen)
                {
                    continue;
                }

                File.WriteAllBytes(newImgPath, jpgBytes);

                var newDict = new JsonObject();
                foreach (var prop in entry.Dict)
                {
                    if (prop.Key is "/DecodeParms" or "/Decode" or "/Length") continue;
                    newDict[prop.Key] = prop.Value?.DeepClone();
                }
                newDict["/Width"] = nw;
                newDict["/Height"] = nh;
                newDict["/Filter"] = "/DCTDecode";
                // GDI+ JPEG encoder always emits 3-channel YCbCr JPEG, so match with /DeviceRGB.
                newDict["/ColorSpace"] = "/DeviceRGB";
                newDict["/BitsPerComponent"] = 8;

                patchObjects[entry.ObjectKey] = new JsonObject
                {
                    ["stream"] = new JsonObject
                    {
                        ["datafile"] = newImgPath,
                        ["dict"] = newDict
                    }
                };
                changed++;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Keep original XObject intact if any single image fails to decode.
            }
        }

        if (changed == 0) return null;

        var patchDoc = new JsonObject
        {
            ["qpdf"] = new JsonArray(
                new JsonObject { ["jsonversion"] = 2 },
                patchObjects
            )
        };

        string patchPath = Path.Combine(streamDir, $"patch_{maxDim}_{quality}_{(grayscale ? "g" : "c")}.json");
        string json = patchDoc.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
        File.WriteAllText(patchPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return patchPath;
    }

    private static Image DecodeEntryImage(EmbeddedImageEntry entry)
    {
        byte[] rawBytes = File.ReadAllBytes(entry.DataFile);
        if (entry.Kind == ImageStreamKind.DctJpeg)
        {
            using var ms = new MemoryStream(rawBytes, writable: false);
            using var temp = Image.FromStream(ms, useEmbeddedColorManagement: true, validateImageData: false);
            return new Bitmap(temp);
        }

        var bmp = new Bitmap(entry.Width, entry.Height, PixelFormat.Format24bppRgb);
        var rect = new Rectangle(0, 0, entry.Width, entry.Height);
        BitmapData data = bmp.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
        try
        {
            int stride = data.Stride;
            byte[] bgr = new byte[stride * entry.Height];
            if (entry.Kind == ImageStreamKind.RawRgbFlate)
            {
                for (int y = 0; y < entry.Height; y++)
                {
                    int srcOff = y * entry.Width * 3;
                    int dstOff = y * stride;
                    for (int x = 0; x < entry.Width; x++)
                    {
                        bgr[dstOff + x * 3] = rawBytes[srcOff + x * 3 + 2];
                        bgr[dstOff + x * 3 + 1] = rawBytes[srcOff + x * 3 + 1];
                        bgr[dstOff + x * 3 + 2] = rawBytes[srcOff + x * 3];
                    }
                }
            }
            else
            {
                for (int y = 0; y < entry.Height; y++)
                {
                    int srcOff = y * entry.Width;
                    int dstOff = y * stride;
                    for (int x = 0; x < entry.Width; x++)
                    {
                        byte g = rawBytes[srcOff + x];
                        bgr[dstOff + x * 3] = g;
                        bgr[dstOff + x * 3 + 1] = g;
                        bgr[dstOff + x * 3 + 2] = g;
                    }
                }
            }
            Marshal.Copy(bgr, 0, data.Scan0, bgr.Length);
        }
        finally
        {
            bmp.UnlockBits(data);
        }
        return bmp;
    }

    public sealed record ProcessRunResult(int ExitCode, string Stdout, string Stderr);

    public static ProcessRunResult RunQpdf(
        string qpdfExe,
        IReadOnlyList<string> args,
        CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = qpdfExe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using var proc = new Process { StartInfo = psi };
        proc.Start();

        using var reg = cancellationToken.Register(() =>
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Ignore race on exit.
            }
        });

        Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync(CancellationToken.None);
        Task<string> stderrTask = proc.StandardError.ReadToEndAsync(CancellationToken.None);

        proc.WaitForExit();
        cancellationToken.ThrowIfCancellationRequested();

        Task.WaitAll(stdoutTask, stderrTask);
        return new ProcessRunResult(proc.ExitCode, stdoutTask.Result, stderrTask.Result);
    }

    private static string FirstLine(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "Không rõ chi tiết";
        foreach (string line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            return line.Trim();
        }
        return text.Trim();
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Best effort cleanup.
        }
    }
}
