# SizeFit

**English** | [Tiếng Việt](#tiếng-việt)

---

## English

A completely **offline** Windows x64 utility for compressing images and PDFs **strictly below a target file size**, merging images into PDFs, batch compressing files, and reordering/rotating/splitting PDF pages.

### Key Features

1. **Compress PDFs & images (`JPEG`, `PNG`, `PDF`) strictly below an exact byte threshold:**
   - Strict comparison rule (`< limitBytes`, `1 MB = 1,000,000 bytes`): selecting `Under 2 MB` means `1,999,999` bytes passes, while `2,000,000` bytes or more triggers further compression.
   - Always compresses from the original file, prioritizing highest visual quality first:
     - **JPEG / PNG images:** lowers JPEG quality first and only downscales resolution after hitting the quality floor; automatically normalizes EXIF Orientation for portrait photos; automatically converts oversized PNGs to white-backed JPEG to meet the target limit.
     - **PDF:** (1) structure + Flate optimization & unreferenced-resource removal (`qpdf`), (2) `qpdf --optimize-images`, (3) embedded image downsampling while preserving text/fonts/OCR, (4) grayscale embedded images keeping text intact, (5) optional **Strong compression (rasterize pages to images)** upon explicit user confirmation.
   - Refuses to overwrite password-protected or digitally signed PDFs; preserves originals and writes output alongside the source file with a `.fit` suffix.

2. **Images to PDF:**
   - Supports `JPG`, `PNG` (flattens transparency onto white), `BMP`, `GIF` (first frame), and multi-frame `TIFF`.
   - Drag and drop directly inside the list to reorder, choose page size (**A4 Portrait / A4 Landscape / Fit to image**), margins (`0 / 10 / 15 mm`), optionally auto-compress `< 2 MB` / `< 1 MB`, or send straight to the main compressor screen.

3. **PDF Pages (Reorder, Rotate, Filter & Split by Size):**
   - Preview page thumbnails via `Windows.Data.Pdf`, drag and drop to reorder, rotate `+90°`, delete pages, filter page ranges (`1-5, 8`), and split a PDF into multiple parts each under `< 1 MB / < 2 MB / < 5 MB`.

4. **Batch Compression:**
   - Drag and drop multiple files or entire folders to compress in bulk into a separate output directory.

### Build from Source

- Windows 10/11 x64
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (supporting `net8.0-windows10.0.19041.0`)
- `qpdf 12.4.3` (`package.ps1` automatically downloads the official `qpdf-12.4.3-mingw64.zip` release if missing from `tools\`)

```powershell
# Run the automated test suite
dotnet run --project tests\SizeFit.Tests\SizeFit.Tests.csproj

# Package the portable Windows x64 release (.zip + SHA256SUMS.txt)
powershell -ExecutionPolicy Bypass -File .\package.ps1
```

### CLI Support (Optional)

```powershell
SizeFit.exe "document.pdf" --max 2MB
```

### License

- SizeFit source code: [MIT License](LICENSE).
- Bundled third-party components in release packages: `qpdf` (Apache-2.0) and `.NET 8 Desktop Runtime` (MIT) — see [packaging/THIRD_PARTY_NOTICES.txt](packaging/THIRD_PARTY_NOTICES.txt) for details.

---

## Tiếng Việt

Tiện ích Windows x64 chạy hoàn toàn **offline** giúp nén ảnh và PDF xuống **dưới mức dung lượng yêu cầu**, ghép nhiều ảnh thành PDF, nén hàng loạt và sắp xếp/xoay/tách trang PDF.

### Tính năng chính

1. **Nén PDF & ảnh (`JPEG`, `PNG`, `PDF`) dưới đúng ngưỡng byte:**
   - Quy tắc so sánh nghiêm ngặt (`< limitBytes`, `1 MB = 1.000.000 byte`): chọn `Dưới 2 MB` thì `1.999.999` byte đạt, `2.000.000` byte trở lên tự động nén tiếp.
   - Luôn nén từ file gốc theo thứ tự ưu tiên chất lượng cao trước:
     - **Ảnh JPEG / PNG:** giảm chất lượng trước, chỉ thu nhỏ độ phân giải sau khi chạm sàn chất lượng; tự chuẩn hóa EXIF Orientation cho ảnh chụp dọc; PNG quá nặng tự chuyển sang JPEG nền trắng để đạt dung lượng.
     - **PDF:** (1) tối ưu cấu trúc + Flate + dọn resource thừa (`qpdf`), (2) `qpdf --optimize-images`, (3) giảm độ phân giải ảnh nhúng vẫn giữ nguyên chữ/font/OCR, (4) ảnh xám giữ chữ, (5) tùy chọn **Nén mạnh (chuyển trang thành ảnh)** khi người dùng xác nhận.
   - Từ chối ghi đè PDF đặt mật khẩu hoặc đã ký số; giữ nguyên file gốc, xuất cạnh file gốc với hậu tố `.fit`.

2. **Ghép ảnh thành PDF:**
   - Hỗ trợ `JPG`, `PNG` (nền trắng cho vùng trong suốt), `BMP`, `GIF` (khung đầu), `TIFF` nhiều trang.
   - Kéo thả trực tiếp trong danh sách để đổi thứ tự, chọn khổ **A4 dọc / A4 ngang / Vừa khít ảnh**, lề `0 / 10 / 15 mm`, tùy chọn tự nén `< 2 MB` / `< 1 MB` hoặc chuyển thẳng sang màn hình nén chính.

3. **Trang PDF (Sắp xếp, Xoay, Lọc & Tách theo dung lượng):**
   - Xem thumbnail từng trang qua `Windows.Data.Pdf`, kéo thả đổi thứ tự, xoay `+90°`, xóa trang, lọc giữ dải trang (`1-5, 8`) và chia nhỏ PDF thành nhiều phần mỗi phần `< 1 MB / < 2 MB / < 5 MB`.

4. **Nén hàng loạt:**
   - Kéo thả nhiều file hoặc cả thư mục vào danh sách để nén đồng loạt sang thư mục xuất riêng.

### Yêu cầu build từ mã nguồn

- Windows 10/11 x64
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (hỗ trợ `net8.0-windows10.0.19041.0`)
- `qpdf 12.4.3` (script `package.ps1` tự động tải bản `qpdf-12.4.3-mingw64.zip` chính thức nếu chưa có trong `tools\`)

```powershell
# Chạy toàn bộ test tự động
dotnet run --project tests\SizeFit.Tests\SizeFit.Tests.csproj

# Đóng gói bản portable Windows x64 (.zip + SHA256SUMS.txt)
powershell -ExecutionPolicy Bypass -File .\package.ps1
```

### Hỗ trợ dòng lệnh (tùy chọn)

```powershell
SizeFit.exe "ho-so.pdf" --max 2MB
```

### Giấy phép

- Mã nguồn SizeFit: [MIT License](LICENSE).
- Thành phần đi kèm trong gói phát hành: `qpdf` (Apache-2.0) và `.NET 8 Desktop Runtime` (MIT) — xem chi tiết tại [packaging/THIRD_PARTY_NOTICES.txt](packaging/THIRD_PARTY_NOTICES.txt).
