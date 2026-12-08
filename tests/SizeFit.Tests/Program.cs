using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text;
using SizeFit.Compression;
using SizeFit.Core;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    [STAThread]
    private static int Main()
    {
        string workDir = Path.Combine(Path.GetTempPath(), "SizeFitTests-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(workDir);
        string? qpdf = PdfFit.ResolveQpdfPath();
        Console.WriteLine($"qpdf resolved: {qpdf ?? "(null)"}");
        Assert(qpdf is not null && File.Exists(qpdf), "qpdf.exe must resolve cleanly");

        try
        {
            RunTest("Boundary_1999999_2000000_2000001_Jpeg", () => TestBoundaryJpeg(workDir));
            RunTest("Boundary_1999999_2000000_2000001_Pdf", () => TestBoundaryPdf(workDir, qpdf!));
            RunTest("Jpeg_QualityOnly_KeepsResolution", () => TestJpegQualityOnly(workDir));
            RunTest("Jpeg_MustDownscale_BelowFloor", () => TestJpegMustDownscale(workDir));
            RunTest("Jpeg_ExifOrientation6_StaysPortrait", () => TestJpegExifOrientation6(workDir));
            RunTest("Pdf_MultiPageImages_ReachesUnder2MB", () => TestPdfMultiPageImages(workDir, qpdf!));
            RunTest("Pdf_ProtectedPassword_RejectedBeforeRewrite", () => TestPdfEncrypted(workDir, qpdf!));
            RunTest("Pdf_Signed_RejectedBeforeRewrite", () => TestPdfSigned(workDir));
            RunTest("Error_CorruptAndUnsupportedAndMissing", () => TestErrors(workDir));
            RunTest("NotReached_And_OptInSave", () => TestNotReachedAndCommit(workDir));
            RunTest("Path_VietnameseDiacritics_Spaces_NoOverwrite", () => TestVietnameseAndCollisions(workDir));
            RunTest("Cancel_MidPdf_CleansTemp_And_CanRerun", () => TestCancelAndRerun(workDir, qpdf!));
            RunTest("Real77PagePdf_ReachesUnder2MB_PreservesPages", () => TestReal77PagePdf(workDir, qpdf!));
            RunTest("Pdf_RasterFallback_OptIn_ReachesTightLimit", () => TestPdfRasterFallback(workDir, qpdf!));
            RunTest("ImageToPdf_Exif_PngAlpha_MultiTiff", () => TestImageToPdfMerge(workDir, qpdf!));
            RunTest("PdfReorder_MoveRotateDelete_ValidatesQpdfOrder", () => TestPdfReorder(workDir, qpdf!));
            RunTest("Png_Compression_ConvertsToJpegUnderLimit", () => TestPngCompression(workDir));
            RunTest("Security_Guards_PixelBomb_Path_Shell", () => TestSecurityGuards(workDir));
            RunTest("BatchCompress_MultipleFiles_Success", () => TestBatchCompress(workDir, qpdf!));
            RunTest("PdfSplit_And_PageRangeFilter", () => TestPdfSplitAndRange(workDir, qpdf!));
            RunTest("UI_Flow_Validation_Keyboard_150DPI", () => TestMainFormUi(workDir));
            RunTest("UI_Dialogs_Merge_Reorder_Batch_Smoke", () => TestMergeAndReorderDialogsUi(workDir));
        }
        finally
        {
            try { Directory.Delete(workDir, true); } catch { }
        }

        Console.WriteLine($"\nSUMMARY: {_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    private static void RunTest(string name, Action body)
    {
        try
        {
            body();
            _passed++;
            Console.WriteLine($"[PASS] {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"[FAIL] {name}: {ex.Message}");
        }
    }

    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new InvalidOperationException(msg);
    }

    private static string Sha256(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    private static void CreateNoisyJpeg(string path, int w, int h, int quality, int targetExactMinBytes = 0)
    {
        using var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        var rng = new Random(w * 31 + h);
        var rect = new Rectangle(0, 0, w, h);
        var data = bmp.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
        byte[] buf = new byte[data.Stride * h];
        for (int y = 0; y < h; y++)
        {
            int row = y * data.Stride;
            for (int x = 0; x < w; x++)
            {
                buf[row + x * 3] = (byte)rng.Next(0, 256);
                buf[row + x * 3 + 1] = (byte)rng.Next(0, 256);
                buf[row + x * 3 + 2] = (byte)rng.Next(0, 256);
            }
        }
        System.Runtime.InteropServices.Marshal.Copy(buf, 0, data.Scan0, buf.Length);
        bmp.UnlockBits(data);

        var codec = ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg");
        using var ep = new EncoderParameters(1);
        ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
        bmp.Save(path, codec, ep);

        if (targetExactMinBytes > 0)
        {
            long cur = new FileInfo(path).Length;
            if (cur < targetExactMinBytes)
            {
                using var fs = new FileStream(path, FileMode.Append, FileAccess.Write);
                fs.Write(new byte[targetExactMinBytes - cur]);
            }
        }
    }

    private static void CreateExactSizeJpeg(string path, int w, int h, int quality, int exactBytes)
    {
        CreateNoisyJpeg(path, w, h, quality);
        long cur = new FileInfo(path).Length;
        Assert(cur <= exactBytes, $"Base JPEG ({cur}) exceeded desired exact size ({exactBytes})");
        if (cur < exactBytes)
        {
            using var fs = new FileStream(path, FileMode.Append, FileAccess.Write);
            fs.Write(new byte[exactBytes - cur]);
        }
        Assert(new FileInfo(path).Length == exactBytes, "Exact size setup failed");
    }

    private static void CreatePdfWithImages(string path, int pages, int imgW, int imgH, int quality, string? extraDictEntry = null)
    {
        var imgFiles = new List<byte[]>();
        string tmpImg = path + ".tmp.jpg";
        for (int p = 0; p < pages; p++)
        {
            CreateNoisyJpeg(tmpImg, imgW, imgH, quality);
            imgFiles.Add(File.ReadAllBytes(tmpImg));
        }
        File.Delete(tmpImg);

        var objs = new List<(int id, byte[] body)>();
        var pageIds = new List<int>();
        int nextId = 3;
        var pageObjs = new List<(int id, byte[] body)>();

        for (int p = 0; p < pages; p++)
        {
            byte[] jpg = imgFiles[p];
            int imgId = nextId++;
            int cntId = nextId++;
            int pageId = nextId++;
            pageIds.Add(pageId);

            using var imgMs = new MemoryStream();
            imgMs.Write(Encoding.ASCII.GetBytes($"<< /Type /XObject /Subtype /Image /Width {imgW} /Height {imgH} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpg.Length} >>\nstream\n"));
            imgMs.Write(jpg);
            imgMs.Write(Encoding.ASCII.GetBytes("\nendstream"));
            pageObjs.Add((imgId, imgMs.ToArray()));

            byte[] cnt = Encoding.ASCII.GetBytes("q 595 0 0 842 0 0 cm /Im1 Do Q\n");
            pageObjs.Add((cntId, Encoding.ASCII.GetBytes($"<< /Length {cnt.Length} >>\nstream\n{Encoding.ASCII.GetString(cnt)}\nendstream")));

            string sigExtra = extraDictEntry ?? "";
            pageObjs.Add((pageId, Encoding.ASCII.GetBytes($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /XObject << /Im1 {imgId} 0 R >> >> /Contents {cntId} 0 R {sigExtra}>>")));
        }

        string kids = string.Join(" ", pageIds.Select(id => $"{id} 0 R"));
        objs.Add((1, Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R >>")));
        objs.Add((2, Encoding.ASCII.GetBytes($"<< /Type /Pages /Kids [{kids}] /Count {pages} >>")));
        objs.AddRange(pageObjs);

        WriteRawPdf(path, objs);
    }

    private static void WriteRawPdf(string path, List<(int id, byte[] body)> objs)
    {
        using var ms = new MemoryStream();
        ms.Write(Encoding.ASCII.GetBytes("%PDF-1.5\n%\xe2\xe3\xcf\xd3\n"));
        var offsets = new Dictionary<int, long>();
        foreach (var (id, body) in objs.OrderBy(o => o.id))
        {
            offsets[id] = ms.Position;
            ms.Write(Encoding.ASCII.GetBytes($"{id} 0 obj\n"));
            ms.Write(body);
            ms.Write(Encoding.ASCII.GetBytes("\nendobj\n"));
        }
        long xrefPos = ms.Position;
        int count = objs.Count + 1;
        ms.Write(Encoding.ASCII.GetBytes($"xref\n0 {count}\n0000000000 65535 f \n"));
        for (int id = 1; id < count; id++)
        {
            ms.Write(Encoding.ASCII.GetBytes($"{offsets[id]:D10} 00000 n \n"));
        }
        ms.Write(Encoding.ASCII.GetBytes($"trailer\n<< /Size {count} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n"));
        File.WriteAllBytes(path, ms.ToArray());
    }

    private static void TestBoundaryJpeg(string root)
    {
        string dir = Path.Combine(root, "b_jpg");
        Directory.CreateDirectory(dir);
        using var svc = new FitService();

        // 1,999,999 -> AlreadyUnderLimit
        string p1 = Path.Combine(dir, "under.jpg");
        CreateExactSizeJpeg(p1, 1200, 1000, 92, 1_999_999);
        string h1 = Sha256(p1);
        var r1 = svc.Run(p1, 2_000_000);
        Assert(r1.Status == FitStatus.AlreadyUnderLimit, $"Expected AlreadyUnderLimit, got {r1.Status}");
        Assert(r1.UsableOutputPath == p1, "Expected original path returned");
        Assert(Sha256(p1) == h1, "Source hash changed");

        // 2,000,000 -> MUST compress to < 2,000,000
        string p2 = Path.Combine(dir, "exact.jpg");
        CreateExactSizeJpeg(p2, 1200, 1000, 92, 2_000_000);
        string h2 = Sha256(p2);
        var r2 = svc.Run(p2, 2_000_000);
        Assert(r2.Status == FitStatus.Success, $"2,000,000 must compress, got {r2.Status}: {r2.Reason}");
        Assert(r2.UsableOutputPath is not null && new FileInfo(r2.UsableOutputPath).Length < 2_000_000, "Output >= 2,000,000");
        Assert(new FileInfo(r2.UsableOutputPath!).Length == r2.ResultBytes, "ResultBytes mismatch on disk");
        Assert(Sha256(p2) == h2, "Source hash changed");

        // 2,000,001 -> MUST compress to < 2,000,000
        string p3 = Path.Combine(dir, "over1.jpg");
        CreateExactSizeJpeg(p3, 1200, 1000, 92, 2_000_001);
        var r3 = svc.Run(p3, 2_000_000);
        Assert(r3.Status == FitStatus.Success && r3.ResultBytes < 2_000_000, "2,000,001 must compress < 2,000,000");
    }

    private static void TestBoundaryPdf(string root, string qpdf)
    {
        string dir = Path.Combine(root, "b_pdf");
        Directory.CreateDirectory(dir);
        using var svc = new FitService(qpdf);

        string basePdf = Path.Combine(dir, "base.pdf");
        CreatePdfWithImages(basePdf, pages: 2, imgW: 900, imgH: 900, quality: 92);
        long baseLen = new FileInfo(basePdf).Length;

        // Test exact boundary using baseLen as limit:
        // Limit = baseLen + 1 -> AlreadyUnderLimit
        var rUnder = svc.Run(basePdf, baseLen + 1);
        Assert(rUnder.Status == FitStatus.AlreadyUnderLimit, $"Expected AlreadyUnderLimit at limit={baseLen + 1}, got {rUnder.Status}");

        // Limit = baseLen (exact match -> NOT strictly under -> must compress!)
        var rExact = svc.Run(basePdf, baseLen);
        Assert(rExact.Status == FitStatus.Success, $"Exact limit==origBytes must compress, got {rExact.Status}: {rExact.Reason}");
        Assert(rExact.UsableOutputPath is not null && new FileInfo(rExact.UsableOutputPath).Length < baseLen, "Compressed PDF not strictly smaller than limit");

        // Limit = baseLen - 1 -> must compress
        string pdf2 = Path.Combine(dir, "base2.pdf");
        File.Copy(basePdf, pdf2);
        var rOver1 = svc.Run(pdf2, baseLen - 1);
        Assert(rOver1.Status == FitStatus.Success && new FileInfo(rOver1.UsableOutputPath!).Length < baseLen - 1, "Limit=orig-1 must succeed < limit");
    }

    private static void TestJpegQualityOnly(string root)
    {
        string dir = Path.Combine(root, "jpg_q");
        Directory.CreateDirectory(dir);
        string src = Path.Combine(dir, "photo.jpg");
        CreateNoisyJpeg(src, 1000, 800, 98);
        long orig = new FileInfo(src).Length;
        long limit = (long)(orig * 0.65);

        using var svc = new FitService();
        var res = svc.Run(src, limit);
        Assert(res.Status == FitStatus.Success && res.ResultBytes < limit, $"Expected Success < {limit}, got {res.Status} ({res.ResultBytes})");
        using var img = Image.FromFile(res.UsableOutputPath!);
        Assert(img.Width == 1000 && img.Height == 800, $"Expected original 1000x800 kept, got {img.Width}x{img.Height}");
    }

    private static void TestJpegMustDownscale(string root)
    {
        string dir = Path.Combine(root, "jpg_ds");
        Directory.CreateDirectory(dir);
        string src = Path.Combine(dir, "huge.jpg");
        CreateNoisyJpeg(src, 1800, 1400, 95);

        using var svc = new FitService();
        var res = svc.Run(src, 180_000);
        Assert(res.Status == FitStatus.Success && res.ResultBytes < 180_000, $"Expected Success < 180KB, got {res.Status} ({res.ResultBytes})");
        using var img = Image.FromFile(res.UsableOutputPath!);
        Assert(img.Width < 1800 && img.Height < 1400, $"Expected downscaled resolution, got {img.Width}x{img.Height}");
    }

    private static void TestJpegExifOrientation6(string root)
    {
        string dir = Path.Combine(root, "jpg_exif");
        Directory.CreateDirectory(dir);
        string src = Path.Combine(dir, "portrait_exif6.jpg");

        // Stored sideways as 1200x600 with Orientation=6 (Rotate 90 CW -> portrait 600x1200)
        using (var bmp = new Bitmap(1200, 600, PixelFormat.Format24bppRgb))
        {
            var rng = new Random(77);
            for (int y = 0; y < 600; y += 2)
                for (int x = 0; x < 1200; x += 2)
                    bmp.SetPixel(x, y, Color.FromArgb(rng.Next(256), rng.Next(256), rng.Next(256)));

            // Grab an existing PropertyItem prototype from any image or create via FormatterServices/Memory
            var prop = (PropertyItem)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(PropertyItem));
            prop.Id = 0x0112;
            prop.Type = 3; // SHORT
            prop.Len = 2;
            prop.Value = BitConverter.GetBytes((ushort)6);
            bmp.SetPropertyItem(prop);

            var codec = ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg");
            using var ep = new EncoderParameters(1);
            ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 95L);
            bmp.Save(src, codec, ep);
        }

        long origLen = new FileInfo(src).Length;
        using var svc = new FitService();
        var res = svc.Run(src, origLen - 10_000);
        Assert(res.Status == FitStatus.Success, $"EXIF compression failed: {res.Reason}");

        using var outImg = Image.FromFile(res.UsableOutputPath!);
        Assert(outImg.Height > outImg.Width, $"Expected portrait (H > W), got {outImg.Width}x{outImg.Height}");
        Assert(!outImg.PropertyIdList.Contains(0x0112), "Expected EXIF Orientation tag removed after physical rotation");
    }

    private static void TestPdfMultiPageImages(string root, string qpdf)
    {
        string dir = Path.Combine(root, "pdf_mp");
        Directory.CreateDirectory(dir);
        string src = Path.Combine(dir, "multi_phone.pdf");
        CreatePdfWithImages(src, pages: 4, imgW: 1600, imgH: 2200, quality: 92);
        long orig = new FileInfo(src).Length;
        Assert(orig > 2_000_000, $"Expected > 2MB source PDF, got {orig}");

        string hashBefore = Sha256(src);
        using var svc = new FitService(qpdf);
        var res = svc.Run(src, 2_000_000);
        Assert(res.Status == FitStatus.Success && res.ResultBytes < 2_000_000, $"Expected PDF < 2MB, got {res.Status} ({res.ResultBytes}): {res.Reason}");
        Assert(Sha256(src) == hashBefore, "Original PDF was altered");

        var p = Process.Start(new ProcessStartInfo(qpdf, $"--show-npages \"{res.UsableOutputPath}\"")
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        })!;
        string npages = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit();
        Assert(npages == "4", $"Expected 4 pages preserved, got {npages}");
    }

    private static void TestPdfEncrypted(string root, string qpdf)
    {
        string dir = Path.Combine(root, "pdf_enc");
        Directory.CreateDirectory(dir);
        string plain = Path.Combine(dir, "plain.pdf");
        string enc = Path.Combine(dir, "locked.pdf");
        CreatePdfWithImages(plain, pages: 1, imgW: 700, imgH: 700, quality: 90);

        var p = Process.Start(new ProcessStartInfo(qpdf, $"--encrypt user123 owner123 256 -- \"{plain}\" \"{enc}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        })!;
        p.WaitForExit();
        Assert(p.ExitCode == 0 && File.Exists(enc), "Failed to create encrypted PDF");

        using var svc = new FitService(qpdf);
        var res = svc.Run(enc, 100_000);
        Assert(res.Status == FitStatus.ProtectedPdf, $"Expected ProtectedPdf, got {res.Status}: {res.Reason}");
    }

    private static void TestPdfSigned(string root)
    {
        string dir = Path.Combine(root, "pdf_sig");
        Directory.CreateDirectory(dir);
        string sigPdf = Path.Combine(dir, "signed.pdf");

        var objs = new List<(int id, byte[] body)>
        {
            (1, Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R] /SigFlags 3 >> >>")),
            (2, Encoding.ASCII.GetBytes("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
            (3, Encoding.ASCII.GetBytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R >>")),
            (4, Encoding.ASCII.GetBytes("<< /Length 12 >>\nstream\nBT ET\nendstream")),
            (5, Encoding.ASCII.GetBytes("<< /Type /Annot /Subtype /Widget /FT /Sig /T (Signature1) /V 6 0 R >>")),
            (6, Encoding.ASCII.GetBytes("<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /adbe.pkcs7.detached /ByteRange [0 100 200 300] >>"))
        };
        WriteRawPdf(sigPdf, objs);

        using var svc = new FitService();
        var res = svc.Run(sigPdf, 100);
        Assert(res.Status == FitStatus.ProtectedPdf, $"Expected ProtectedPdf for signed PDF, got {res.Status}: {res.Reason}");
    }

    private static void TestErrors(string root)
    {
        string dir = Path.Combine(root, "errs");
        Directory.CreateDirectory(dir);
        using var svc = new FitService();

        var rMissing = svc.Run(Path.Combine(dir, "nope.pdf"), 1_000_000);
        Assert(rMissing.Status == FitStatus.ReadError, $"Expected ReadError, got {rMissing.Status}");

        string txt = Path.Combine(dir, "note.txt");
        File.WriteAllText(txt, "hello");
        var rTxt = svc.Run(txt, 1_000_000);
        Assert(rTxt.Status == FitStatus.UnsupportedFormat, $"Expected UnsupportedFormat, got {rTxt.Status}");

        string badJpg = Path.Combine(dir, "corrupt.jpg");
        File.WriteAllBytes(badJpg, Encoding.ASCII.GetBytes("NOT_A_JPEG_FILE_123456"));
        var rBadJpg = svc.Run(badJpg, 10);
        Assert(rBadJpg.Status == FitStatus.InvalidOrCorruptFile, $"Expected InvalidOrCorruptFile, got {rBadJpg.Status}");

        string badPdf = Path.Combine(dir, "corrupt.pdf");
        File.WriteAllBytes(badPdf, Encoding.ASCII.GetBytes("NOT_A_PDF_FILE_123456"));
        var rBadPdf = svc.Run(badPdf, 10);
        Assert(rBadPdf.Status == FitStatus.InvalidOrCorruptFile, $"Expected InvalidOrCorruptFile, got {rBadPdf.Status}");
    }

    private static void TestNotReachedAndCommit(string root)
    {
        string dir = Path.Combine(root, "not_reached");
        Directory.CreateDirectory(dir);
        string src = Path.Combine(dir, "photo.jpg");
        CreateNoisyJpeg(src, 1400, 1400, 95);

        using var svc = new FitService();
        var res = svc.Run(src, 500); // impossible < 500 bytes
        Assert(res.Status == FitStatus.NotReached, $"Expected NotReached, got {res.Status}");
        Assert(res.UsableOutputPath is null, "Should not write final file before user opts in");
        Assert(res.PendingSmallestTempPath is not null && File.Exists(res.PendingSmallestTempPath), "Pending smallest temp missing");
        Assert(res.ResultBytes >= 500, "ResultBytes should be >= limit");

        var saved = svc.CommitPendingSmallest(res);
        Assert(saved.Status == FitStatus.NotReached, "Committed status must remain NotReached");
        Assert(saved.UsableOutputPath is not null && File.Exists(saved.UsableOutputPath), "Opt-in saved file missing");
        Assert(Path.GetFileName(saved.UsableOutputPath!) == "photo.fit.jpg", "Expected photo.fit.jpg");
    }

    private static void TestVietnameseAndCollisions(string root)
    {
        string dir = Path.Combine(root, "Thư mục có dấu");
        Directory.CreateDirectory(dir);
        string src = Path.Combine(dir, "Hồ sơ xin việc 2026.jpg");
        CreateNoisyJpeg(src, 1000, 1000, 95);
        long orig = new FileInfo(src).Length;

        // Pre-occupy .fit.jpg and .fit (2).jpg
        string col1 = Path.Combine(dir, "Hồ sơ xin việc 2026.fit.jpg");
        string col2 = Path.Combine(dir, "Hồ sơ xin việc 2026.fit (2).jpg");
        File.WriteAllText(col1, "DO_NOT_OVERWRITE_1");
        File.WriteAllText(col2, "DO_NOT_OVERWRITE_2");

        using var svc = new FitService();
        var res = svc.Run(src, orig / 2);
        Assert(res.Status == FitStatus.Success, $"Vietnamese path failed: {res.Reason}");
        Assert(Path.GetFileName(res.UsableOutputPath!) == "Hồ sơ xin việc 2026.fit (3).jpg",
            $"Expected .fit (3).jpg, got {Path.GetFileName(res.UsableOutputPath)}");
        Assert(File.ReadAllText(col1) == "DO_NOT_OVERWRITE_1", "Collision 1 was overwritten!");
        Assert(File.ReadAllText(col2) == "DO_NOT_OVERWRITE_2", "Collision 2 was overwritten!");
    }

    private static void TestCancelAndRerun(string root, string qpdf)
    {
        string dir = Path.Combine(root, "cancel");
        Directory.CreateDirectory(dir);
        string src = Path.Combine(dir, "big.pdf");
        CreatePdfWithImages(src, pages: 6, imgW: 1600, imgH: 2000, quality: 92);

        using var svc = new FitService(qpdf);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(350));
        var cancelled = svc.Run(src, 200_000, cancellationToken: cts.Token);
        Assert(cancelled.Status == FitStatus.Cancelled, $"Expected Cancelled, got {cancelled.Status}");

        // Immediately rerun without cancellation
        var rerun = svc.Run(src, 2_000_000);
        Assert(rerun.Status == FitStatus.Success && rerun.ResultBytes < 2_000_000,
            $"Rerun after cancel failed: {rerun.Status} ({rerun.Reason})");
    }

    private static void TestReal77PagePdf(string root, string qpdf)
    {
        string? userPdf = Environment.GetEnvironmentVariable("SIZEFIT_REAL_TEST_PDF");
        if (string.IsNullOrWhiteSpace(userPdf) || !File.Exists(userPdf))
        {
            Console.WriteLine("  (skipped TestReal77PagePdf: SIZEFIT_REAL_TEST_PDF not set)");
            return;
        }

        string dir = Path.Combine(root, "real77");
        Directory.CreateDirectory(dir);
        string src = Path.Combine(dir, "DiaChat_Chuong4.pdf");
        File.Copy(userPdf, src);

        using var svc = new FitService(qpdf);
        var res = svc.Run(src, 2_000_000);
        Assert(res.Status == FitStatus.Success, $"Expected Success < 2MB on 77-page PDF, got {res.Status} ({res.ResultBytes}): {res.Reason}");
        Assert(res.UsableOutputPath is not null && new FileInfo(res.UsableOutputPath).Length < 2_000_000, "Output >= 2,000,000");
        Assert(!res.IsRasterized, "Should pass < 2MB while preserving text/fonts without rasterizing");

        var pPages = Process.Start(new ProcessStartInfo(qpdf, $"--show-npages \"{res.UsableOutputPath}\"")
        {
            RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true
        })!;
        string npages = pPages.StandardOutput.ReadToEnd().Trim();
        pPages.WaitForExit();
        Assert(npages == "77", $"Expected 77 pages preserved, got {npages}");

        var pChk = Process.Start(new ProcessStartInfo(qpdf, $"--check \"{res.UsableOutputPath}\"")
        {
            UseShellExecute = false, CreateNoWindow = true
        })!;
        pChk.WaitForExit();
        Assert(pChk.ExitCode is 0 or 3, $"qpdf --check failed with {pChk.ExitCode}");

        // Render page 9 & page 10 of compressed 77-page PDF for visual inspection
        string shotDir = Environment.GetEnvironmentVariable("SIZEFIT_UI_SHOT_DIR") ?? Path.Combine(root, "ui_shots");
        Directory.CreateDirectory(shotDir);
        using (var b9 = PdfReorderService.RenderPageThumbnailAsync(res.UsableOutputPath!, 9, 900).GetAwaiter().GetResult())
            b9.Save(Path.Combine(shotDir, "real77_p9_compressed.png"), ImageFormat.Png);
        using (var b10 = PdfReorderService.RenderPageThumbnailAsync(res.UsableOutputPath!, 10, 900).GetAwaiter().GetResult())
            b10.Save(Path.Combine(shotDir, "real77_p10_compressed.png"), ImageFormat.Png);

        Console.WriteLine($"  Real 77-page PDF: {res.OriginalBytes:N0} -> {res.ResultBytes:N0} bytes ({res.ConfigUsed})");
    }

    private static void TestPdfRasterFallback(string root, string qpdf)
    {
        string dir = Path.Combine(root, "raster_fb");
        Directory.CreateDirectory(dir);
        string src = Path.Combine(dir, "vector_heavy.pdf");

        // Build a 1-page PDF with 4,000 vector line segments so Flate content stream stays ~45+ KB
        // even after lossless qpdf compression -> Tiers 1-4 cannot shrink vector paths below 30 KB,
        // while RasterFallback converts the page into a compact JPEG < 30 KB.
        var sb = new StringBuilder();
        var rng = new Random(99);
        sb.AppendLine("0.2 0.2 0.2 RG 0.5 w");
        for (int i = 0; i < 3500; i++)
        {
            sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,
                "{0:0.##} {1:0.##} m {2:0.##} {3:0.##} l S\n",
                rng.NextDouble() * 550 + 20, rng.NextDouble() * 800 + 20,
                rng.NextDouble() * 550 + 20, rng.NextDouble() * 800 + 20);
        }
        byte[] content = Encoding.ASCII.GetBytes(sb.ToString());
        var objs = new List<(int id, byte[] body)>
        {
            (1, Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R >>")),
            (2, Encoding.ASCII.GetBytes("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
            (3, Encoding.ASCII.GetBytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R >>")),
            (4, Encoding.ASCII.GetBytes($"<< /Length {content.Length} >>\nstream\n{sb}\nendstream"))
        };
        WriteRawPdf(src, objs);

        using var svc = new FitService(qpdf);
        var r1 = svc.Run(src, 30_000, rasterFallbackOnly: false);
        Assert(r1.Status == FitStatus.NotReached && r1.CanRasterizeFallback,
            $"Expected NotReached+CanRasterizeFallback, got {r1.Status} (can={r1.CanRasterizeFallback}, bytes={r1.ResultBytes})");

        var r2 = svc.Run(src, 30_000, rasterFallbackOnly: true);
        Assert(r2.Status == FitStatus.Success && r2.IsRasterized && r2.ResultBytes < 30_000,
            $"Expected RasterFallback Success < 30KB, got {r2.Status} ({r2.ResultBytes}): {r2.Reason}");
    }

    private static void TestImageToPdfMerge(string root, string qpdf)
    {
        string dir = Path.Combine(root, "img2pdf");
        Directory.CreateDirectory(dir);

        // 1. JPEG with EXIF 6 (1200x600 -> upright 600x1200)
        string jpgExif = Path.Combine(dir, "exif6.jpg");
        using (var bmp = new Bitmap(1200, 600, PixelFormat.Format24bppRgb))
        {
            using (var g = Graphics.FromImage(bmp)) g.Clear(Color.CornflowerBlue);
            var prop = (PropertyItem)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(PropertyItem));
            prop.Id = 0x0112; prop.Type = 3; prop.Len = 2; prop.Value = BitConverter.GetBytes((ushort)6);
            bmp.SetPropertyItem(prop);
            bmp.Save(jpgExif, ImageFormat.Jpeg);
        }

        // 2. PNG with transparent background
        string pngAlpha = Path.Combine(dir, "alpha.png");
        using (var bmp = new Bitmap(400, 300, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.FillRectangle(Brushes.DarkOrange, 50, 50, 300, 200);
            }
            bmp.Save(pngAlpha, ImageFormat.Png);
        }

        // 3. Multi-frame 2-page TIFF
        string multiTiff = Path.Combine(dir, "pages.tif");
        var tiffCodec = ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/tiff");
        using (var p1 = new Bitmap(500, 700, PixelFormat.Format24bppRgb))
        using (var p2 = new Bitmap(500, 700, PixelFormat.Format24bppRgb))
        {
            using (var g1 = Graphics.FromImage(p1)) g1.Clear(Color.LightGreen);
            using (var g2 = Graphics.FromImage(p2)) g2.Clear(Color.LightCoral);
            using var epSave = new EncoderParameters(1);
            epSave.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.SaveFlag, (long)EncoderValue.MultiFrame);
            p1.Save(multiTiff, tiffCodec, epSave);
            using var epAdd = new EncoderParameters(1);
            epAdd.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.SaveFlag, (long)EncoderValue.FrameDimensionPage);
            p1.SaveAdd(p2, epAdd);
            using var epFlush = new EncoderParameters(1);
            epFlush.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.SaveFlag, (long)EncoderValue.Flush);
            p1.SaveAdd(epFlush);
        }

        var items = new List<ImageMergeItem>();
        items.AddRange(ImageToPdfService.InspectImageFile(jpgExif));
        items.AddRange(ImageToPdfService.InspectImageFile(pngAlpha));
        items.AddRange(ImageToPdfService.InspectImageFile(multiTiff));
        Assert(items.Count == 4, $"Expected 4 pages (1+1+2 TIFF frames), got {items.Count}");
        Assert(items[0].Height > items[0].Width, $"Expected EXIF6 upright portrait dims, got {items[0].Width}x{items[0].Height}");

        string outPdf = Path.Combine(dir, "merged.pdf");
        var svc = new ImageToPdfService(qpdf);
        var res = svc.BuildPdf(items, outPdf, PdfPageSizeMode.FitImage, marginMm: 10.0);
        Assert(res.Success && res.OutputPath is not null && File.Exists(res.OutputPath), $"Merge failed: {res.Message}");

        var pPages = Process.Start(new ProcessStartInfo(qpdf, $"--show-npages \"{res.OutputPath}\"")
        {
            RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true
        })!;
        Assert(pPages.StandardOutput.ReadToEnd().Trim() == "4", "Merged PDF must have 4 pages");
        pPages.WaitForExit();
    }

    private static void TestPdfReorder(string root, string qpdf)
    {
        string dir = Path.Combine(root, "reorder");
        Directory.CreateDirectory(dir);
        string src = Path.Combine(dir, "four.pdf");
        CreatePdfWithImages(src, pages: 4, imgW: 400, imgH: 500, quality: 80);
        string origHash = Sha256(src);

        var svc = new PdfReorderService(qpdf);
        var load = svc.InspectAndCountPages(src);
        Assert(load.Success && load.PageCount == 4, $"Expected 4 pages, got {load.PageCount}: {load.Message}");

        // Reorder [3 (+90), 1 (0), 4 (+180)] and drop page 2
        var specs = new List<PdfPageOrderSpec>
        {
            new(3, 90),
            new(1, 0),
            new(4, 180)
        };
        var save = svc.SaveReordered(src, specs);
        Assert(save.Success && save.OutputPath is not null && save.PageCount == 3, $"Reorder save failed: {save.Message}");
        Assert(Sha256(src) == origHash, "Source PDF was modified!");

        // Verify rotations applied to NEW positions 1 (+90), 2 (none), 3 (+180) via qpdf --json
        var pJson = Process.Start(new ProcessStartInfo(qpdf, $"--json \"{save.OutputPath}\"")
        {
            RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true
        })!;
        string jText = pJson.StandardOutput.ReadToEnd();
        pJson.WaitForExit();
        var doc = System.Text.Json.Nodes.JsonNode.Parse(jText)!;
        var pagesArr = doc["pages"]!.AsArray();
        Assert(pagesArr.Count == 3, $"Expected 3 pages in JSON, got {pagesArr.Count}");
        var objs = doc["qpdf"]![1]!.AsObject();
        int RotOf(int idx0)
        {
            string objKey = "obj:" + pagesArr[idx0]!["object"]!.GetValue<string>();
            var val = objs[objKey]!["value"]!.AsObject();
            return val.ContainsKey("/Rotate") ? val["/Rotate"]!.GetValue<int>() : 0;
        }
        Assert(RotOf(0) == 90, $"Expected page 1 rotate 90, got {RotOf(0)}");
        Assert(RotOf(1) == 0, $"Expected page 2 rotate 0, got {RotOf(1)}");
        Assert(RotOf(2) == 180, $"Expected page 3 rotate 180, got {RotOf(2)}");
    }

    private static void TestMergeAndReorderDialogsUi(string root)
    {
        string dir = Path.Combine(root, "ui_extra");
        Directory.CreateDirectory(dir);
        string img1 = Path.Combine(dir, "a.jpg");
        string img2 = Path.Combine(dir, "b.jpg");
        CreateNoisyJpeg(img1, 400, 500, 85);
        CreateNoisyJpeg(img2, 400, 500, 85);
        string outMerged = Path.Combine(dir, "ui_merged.pdf");

        string shotDir = Environment.GetEnvironmentVariable("SIZEFIT_UI_SHOT_DIR") ?? Path.Combine(root, "ui_shots");
        Directory.CreateDirectory(shotDir);

        Exception? uiErr = null;
        using var mergeDlg = new SizeFit.UI.ImagesToPdfForm();
        mergeDlg.StartPosition = FormStartPosition.Manual;
        mergeDlg.Location = new Point(-2000, -2000);
        mergeDlg.Shown += async (_, _) =>
        {
            try
            {
                mergeDlg.AddImagePaths([img1, img2]);
                var mRes = await mergeDlg.BuildPdfToPathAsync(outMerged);
                Assert(mRes.Success && File.Exists(outMerged), $"ImagesToPdfForm failed: {mRes.Message}");
                using var bMerge = CaptureForm(mergeDlg);
                bMerge.Save(Path.Combine(shotDir, "ui_v03_merge.png"), ImageFormat.Png);
            }
            catch (Exception ex) { uiErr = ex; }
            finally { mergeDlg.Close(); }
        };
        Application.Run(mergeDlg);
        if (uiErr is not null) throw uiErr;

        using var reorderDlg = new SizeFit.UI.ReorderPagesForm(outMerged);
        reorderDlg.StartPosition = FormStartPosition.Manual;
        reorderDlg.Location = new Point(-2000, -2000);
        reorderDlg.Shown += async (_, _) =>
        {
            try
            {
                await Task.Delay(300);
                Assert(reorderDlg.PageListViewHeight >= 220, $"ReorderPagesForm canvas collapsed: {reorderDlg.PageListViewHeight}px");
                var rRes = await reorderDlg.SaveToPathAsync(Path.Combine(dir, "ui_reordered.pdf"));
                Assert(rRes.Success && rRes.PageCount == 2, $"ReorderPagesForm failed: {rRes.Message}");
                Assert(reorderDlg.PageListViewHeight >= 220, $"ReorderPagesForm canvas collapsed after save: {reorderDlg.PageListViewHeight}px");
                using var bReorder = CaptureForm(reorderDlg);
                bReorder.Save(Path.Combine(shotDir, "ui_v03_reorder.png"), ImageFormat.Png);
            }
            catch (Exception ex) { uiErr = ex; }
            finally { reorderDlg.Close(); }
        };
        Application.Run(reorderDlg);
        if (uiErr is not null) throw uiErr;

        using var batchDlg = new SizeFit.UI.BatchCompressForm();
        batchDlg.StartPosition = FormStartPosition.Manual;
        batchDlg.Location = new Point(-2000, -2000);
        batchDlg.Shown += async (_, _) =>
        {
            try
            {
                batchDlg.AddPaths([img1, outMerged]);
                var bSummary = await batchDlg.RunBatchAsync();
                Assert(bSummary is not null && bSummary.Failed == 0, "BatchCompressForm failed");
                using var bBatch = CaptureForm(batchDlg);
                bBatch.Save(Path.Combine(shotDir, "ui_v03_batch.png"), ImageFormat.Png);
            }
            catch (Exception ex) { uiErr = ex; }
            finally { batchDlg.Close(); }
        };
        Application.Run(batchDlg);
        if (uiErr is not null) throw uiErr;
    }

    private static void TestPngCompression(string root)
    {
        string dir = Path.Combine(root, "png_comp");
        Directory.CreateDirectory(dir);
        string src = Path.Combine(dir, "screenshot.png");

        // Noisy 1200x900 PNG (> 2 MB uncompressed/PNG) -> compresses via JPEG < 300 KB
        using (var bmp = new Bitmap(1200, 900, PixelFormat.Format32bppArgb))
        {
            var rng = new Random(123);
            var data = bmp.LockBits(new Rectangle(0, 0, 1200, 900), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            byte[] buf = new byte[data.Stride * 900];
            rng.NextBytes(buf);
            for (int i = 3; i < buf.Length; i += 4) buf[i] = 255;
            System.Runtime.InteropServices.Marshal.Copy(buf, 0, data.Scan0, buf.Length);
            bmp.UnlockBits(data);
            bmp.Save(src, ImageFormat.Png);
        }

        long orig = new FileInfo(src).Length;
        Assert(orig > 500_000, $"Expected large PNG, got {orig}");

        using var svc = new FitService();
        var res = svc.Run(src, 300_000);
        Assert(res.Status == FitStatus.Success && res.ConvertedPngToJpeg, $"Expected PNG->JPEG Success, got {res.Status}: {res.Reason}");
        Assert(res.UsableOutputPath!.EndsWith(".fit.jpg", StringComparison.OrdinalIgnoreCase), $"Expected .fit.jpg, got {res.UsableOutputPath}");
        Assert(new FileInfo(res.UsableOutputPath).Length < 300_000, "Output PNG->JPEG >= 300KB");
    }

    private static void TestSecurityGuards(string root)
    {
        Assert(!SafetyGuards.IsSafeImageDimensions(40_000, 40_000), "40000x40000 bomb must be rejected");
        Assert(!SafetyGuards.IsSafeImageDimensions(15_000, 10_000), "150MP must be rejected");
        Assert(SafetyGuards.IsSafeImageDimensions(4000, 3000), "12MP should be allowed");

        string exeFake = Path.Combine(root, "evil.exe");
        File.WriteAllText(exeFake, "MZ");
        Assert(!SafetyGuards.IsAllowedShellOpenPath(exeFake), ".exe must be blocked from shell open");

        string norm = SafetyGuards.NormalizeFullPath("-dash-file.pdf");
        Assert(!norm.StartsWith('-'), $"Normalized path must not start with '-': {norm}");
    }

    private static void TestBatchCompress(string root, string qpdf)
    {
        string dir = Path.Combine(root, "batch_in");
        string outDir = Path.Combine(root, "batch_out");
        Directory.CreateDirectory(dir);

        string jpg = Path.Combine(dir, "pic.jpg");
        CreateNoisyJpeg(jpg, 1200, 900, 95);
        string pdf = Path.Combine(dir, "doc.pdf");
        CreatePdfWithImages(pdf, pages: 3, imgW: 1200, imgH: 1600, quality: 92);

        var collected = BatchFitService.CollectSupportedFiles([dir]);
        Assert(collected.Count == 2, $"Expected 2 supported files, got {collected.Count}");

        var batchSvc = new BatchFitService(qpdf);
        var summary = batchSvc.RunBatch(collected, 800_000, outDir);
        Assert(!summary.WasCancelled && summary.Failed == 0 && summary.NotReached == 0,
            $"Batch unexpected state: succ={summary.Succeeded} notReached={summary.NotReached} fail={summary.Failed}");
        Assert(summary.Succeeded + summary.AlreadyUnderLimit == 2, "Expected both files under 800KB");
    }

    private static void TestPdfSplitAndRange(string root, string qpdf)
    {
        var parsed = PdfReorderService.ParsePageRangeSelection("3, 1-2, 4", 5);
        Assert(parsed.SequenceEqual([3, 1, 2, 4]), "Page range parser mismatch");

        string dir = Path.Combine(root, "split_test");
        string outDir = Path.Combine(dir, "parts");
        Directory.CreateDirectory(dir);
        string src = Path.Combine(dir, "six.pdf");
        CreatePdfWithImages(src, pages: 6, imgW: 900, imgH: 1100, quality: 88);

        var svc = new PdfReorderService(qpdf);
        var split = svc.SplitPdfByMaxBytes(src, 800_000, outDir);
        Assert(split.Success && split.Parts.Count >= 2, $"Expected >=2 split parts, got success={split.Success} count={split.Parts.Count}: {split.Message}");
        int totalPages = 0;
        foreach (var part in split.Parts)
        {
            Assert(File.Exists(part.OutputPath) && part.Bytes < 800_000, $"Part {part.OutputPath} exceeded 800KB ({part.Bytes})");
            totalPages += (part.EndPage - part.StartPage + 1);
        }
        Assert(totalPages == 6, $"Expected total 6 pages across parts, got {totalPages}");
    }

    private static T FindControl<T>(Control root, string name) where T : Control
    {
        var found = root.Controls.Find(name, searchAllChildren: true);
        Assert(found.Length > 0, $"Control '{name}' not found");
        return (T)found[0];
    }

    private static Bitmap CaptureForm(Form form)
    {
        form.PerformLayout();
        Application.DoEvents();
        var bmp = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
        return bmp;
    }

    private static void TestMainFormUi(string root)
    {
        string dir = Path.Combine(root, "ui");
        Directory.CreateDirectory(dir);
        string srcPdf = Path.Combine(dir, "Ho-so.pdf");
        CreatePdfWithImages(srcPdf, pages: 4, imgW: 1600, imgH: 2200, quality: 92);

        string shotDir = Environment.GetEnvironmentVariable("SIZEFIT_UI_SHOT_DIR") ?? Path.Combine(root, "ui_shots");
        Directory.CreateDirectory(shotDir);

        Exception? uiFailure = null;
        using var form = new SizeFit.UI.MainForm();
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-2000, -2000);

        form.Shown += async (_, _) =>
        {
            try
            {
                await Task.Delay(50);
                var compressBtn = FindControl<Button>(form, "CompressButton");
                var preset2 = FindControl<Button>(form, "Preset2Btn");
                var presetCustom = FindControl<Button>(form, "PresetCustomBtn");
                var customBox = FindControl<TextBox>(form, "CustomMbTextBox");
                var resultTitle = FindControl<Label>(form, "ResultTitleLabel");
                var openFileBtn = FindControl<Button>(form, "OpenFileButton");
                var openFolderBtn = FindControl<Button>(form, "OpenFolderButton");
                var saveSmallestBtn = FindControl<Button>(form, "SaveSmallestButton");

                // 1. Initial blank state: no preset selected, button disabled
                Assert(!compressBtn.Enabled, "CompressButton must start disabled");
                using (var bEmpty = CaptureForm(form)) bEmpty.Save(Path.Combine(shotDir, "ui_empty.png"), ImageFormat.Png);

                // 2. Select file
                var setMethod = typeof(SizeFit.UI.MainForm).GetMethod("SetSelectedFile",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                setMethod.Invoke(form, [srcPdf]);
                await Task.Delay(30);

                // 3. Reject 0 and negative custom limits
                presetCustom.PerformClick();
                customBox.Text = "0";
                Assert(!compressBtn.Enabled, "Limit 0 must be rejected");
                customBox.Text = "-2";
                Assert(!compressBtn.Enabled, "Negative limit must be rejected");
                customBox.Text = "1,5";
                Assert(compressBtn.Enabled && compressBtn.Text.Contains("1,5 MB"), $"Expected 1,5 MB CTA, got {compressBtn.Text}");

                // 4. Switch to 2 MB preset and run real async compression
                preset2.PerformClick();
                Assert(compressBtn.Text == "Nén xuống dưới 2 MB", $"Unexpected CTA: {compressBtn.Text}");
                compressBtn.PerformClick();

                var sw = Stopwatch.StartNew();
                while (sw.Elapsed < TimeSpan.FromSeconds(30))
                {
                    await Task.Delay(50);
                    if (openFileBtn.Visible && resultTitle.Text.StartsWith("Đạt", StringComparison.Ordinal))
                        break;
                }
                Assert(resultTitle.Text.StartsWith("Đạt · Dưới 2 MB", StringComparison.Ordinal), $"Expected Đạt result, got '{resultTitle.Text}'");
                Assert(openFileBtn.Visible && openFolderBtn.Visible, "Open file & Open folder buttons must be visible");
                using (var bSuccess = CaptureForm(form)) bSuccess.Save(Path.Combine(shotDir, "ui_success.png"), ImageFormat.Png);

                // 5. Verify keyboard tab traversal
                int visited = 0;
                Control? cur = form.GetNextControl(null, true);
                while (cur is not null && visited < 40)
                {
                    if (cur.TabStop && cur.CanSelect) visited++;
                    cur = form.GetNextControl(cur, true);
                }
                Assert(visited >= 6, $"Expected >=6 keyboard-tabbable controls, found {visited}");

                // 6. Test 150% DPI scaling layout
                form.Scale(new SizeF(1.5f, 1.5f));
                form.PerformLayout();
                await Task.Delay(30);
                Assert(openFolderBtn.Right <= form.ClientSize.Width, $"150% DPI overflow: openFolderBtn.Right={openFolderBtn.Right} > ClientWidth={form.ClientSize.Width}");
                Assert(compressBtn.Right <= form.ClientSize.Width, $"150% DPI overflow: compressBtn.Right={compressBtn.Right} > ClientWidth={form.ClientSize.Width}");
                using (var b150 = CaptureForm(form)) b150.Save(Path.Combine(shotDir, "ui_success_150dpi.png"), ImageFormat.Png);

                // 7. Test NotReached UI state & opt-in save button
                presetCustom.PerformClick();
                customBox.Text = "0,001";
                compressBtn.PerformClick();
                sw.Restart();
                while (sw.Elapsed < TimeSpan.FromSeconds(30))
                {
                    await Task.Delay(50);
                    if (saveSmallestBtn.Visible) break;
                }
                Assert(resultTitle.Text.StartsWith("Chưa đạt", StringComparison.Ordinal), $"Expected Chưa đạt, got '{resultTitle.Text}'");
                Assert(saveSmallestBtn.Visible, "SaveSmallestButton must be visible on NotReached");
                var rasterBtn = FindControl<Button>(form, "RasterFallbackButton");
                Assert(rasterBtn.Visible, "RasterFallbackButton must be visible when PDF fallback applies");
                Assert(FindControl<Button>(form, "MergeImagesButton").Visible, "MergeImagesButton must be visible");
                Assert(FindControl<Button>(form, "ReorderPdfButton").Visible, "ReorderPdfButton must be visible");
                using (var bWarn = CaptureForm(form)) bWarn.Save(Path.Combine(shotDir, "ui_v02_notreached.png"), ImageFormat.Png);
            }
            catch (Exception ex)
            {
                uiFailure = ex;
            }
            finally
            {
                form.Close();
            }
        };

        Application.Run(form);
        if (uiFailure is not null) throw uiFailure;
        Console.WriteLine($"UI screenshots saved in {shotDir}");
    }
}
