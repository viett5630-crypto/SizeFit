using SizeFit.Core;

namespace SizeFit.UI;

public sealed class ReorderPagesForm : Form
{
    private readonly PdfReorderService _service = new();
    private readonly List<PageSlot> _pages = [];
    private string? _sourcePdfPath;
    private int _originalPageCount;
    private CancellationTokenSource? _thumbCts;
    private CancellationTokenSource? _workCts;
    private bool _isBusy;
    private string? _lastOutputPdf;
    private string? _lastSplitDir;
    private int _dragSourceIndex = -1;

    public string? ResultPdfToCompressPath { get; private set; }

    private sealed class PageSlot
    {
        public int OriginalPage { get; init; }
        public int AddedRotation { get; set; }
        public string ImageKey { get; init; } = string.Empty;
    }

    private readonly Label _fileInfoLabel;
    private readonly Button _pickPdfBtn;

    private readonly Button _upBtn;
    private readonly Button _downBtn;
    private readonly Button _rotateBtn;
    private readonly Button _deleteBtn;
    private readonly Button _resetBtn;
    private readonly TextBox _rangeBox;
    private readonly Button _applyRangeBtn;
    private readonly ComboBox _splitLimitCombo;
    private readonly Button _splitBtn;

    private readonly Panel _emptyHintPanel;
    private readonly ListView _pageListView;
    private readonly ImageList _thumbList;
    private const string DefaultHintText = "Mẹo: Kéo thả thẻ trang để đổi vị trí · Phím R xoay +90° · Del xóa trang · Alt+↑/↓ di chuyển";
    internal int PageListViewHeight => _pageListView.Height;
    private readonly Button _saveBtn;
    private readonly Button _cancelBtn;
    private readonly ProgressBar _progressBar;
    private readonly Label _statusLabel;

    private readonly Panel _resultBanner;
    private readonly Label _resultLabel;
    private readonly Button _openFileBtn;
    private readonly Button _openFolderBtn;
    private readonly Button _compressNextBtn;

    public ReorderPagesForm(string? initialPdfPath = null)
    {
        Text = "SizeFit · Trang PDF (Sắp xếp, Xoay & Tách)";
        BackColor = UiTheme.BgWindow;
        ForeColor = UiTheme.TextPrimary;
        Font = new Font("Segoe UI", 9.5f);
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(840, 680);
        Size = new Size(880, 720);
        AllowDrop = true;

        var headerBar = UiTheme.CreateHeaderBar(
            "Chỉnh thứ tự, xoay & tách trang PDF",
            "Kéo thả thẻ trang để đổi thứ tự · Giữ nguyên font chữ, vector và lớp OCR của tài liệu gốc");

        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 6,
            Padding = new Padding(22, 14, 22, 18),
            BackColor = UiTheme.BgWindow
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // 1. File bar card
        var fileCard = UiTheme.CreateBorderedCard(UiTheme.BgCard, UiTheme.BorderSubtle, new Padding(12, 10, 12, 10), DockStyle.Fill);
        fileCard.Margin = new Padding(0, 0, 0, 10);
        var topBar = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, BackColor = UiTheme.BgCard };
        topBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        topBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _fileInfoLabel = new Label
        {
            Name = "ReorderFileInfoLabel",
            Text = "Chưa chọn file PDF (kéo thả PDF vào đây hoặc bấm Chọn PDF)",
            Font = new Font("Segoe UI", 10f, FontStyle.Bold),
            ForeColor = UiTheme.TextPrimary,
            AutoSize = true,
            UseMnemonic = false,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 5, 10, 0)
        };
        _pickPdfBtn = UiTheme.CreateSecondaryButton("Chọn PDF...", width: 112, height: 32, tabIndex: 1);
        _pickPdfBtn.Click += (_, _) => PickPdfDialog();
        topBar.Controls.Add(_fileInfoLabel, 0, 0);
        topBar.Controls.Add(_pickPdfBtn, 1, 0);
        fileCard.Controls.Add(topBar);
        body.Controls.Add(fileCard, 0, 0);

        // 2. Action + Range + Split toolbar card (2 clean non-wrapping rows)
        var toolsCard = UiTheme.CreateBorderedCard(UiTheme.BgCard, UiTheme.BorderSubtle, new Padding(12, 8, 12, 8), DockStyle.Fill);
        toolsCard.Margin = new Padding(0, 0, 0, 10);
        var toolsRows = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = UiTheme.BgCard
        };
        toolsRows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        toolsRows.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        toolsRows.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var row1Flow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            BackColor = UiTheme.BgCard,
            Margin = new Padding(0, 0, 0, 6)
        };
        var row2Flow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            BackColor = UiTheme.BgCard,
            Margin = new Padding(0)
        };

        _upBtn = UiTheme.CreateSecondaryButton("↑ Lên", width: 84, height: 32, tabIndex: 2);
        _downBtn = UiTheme.CreateSecondaryButton("↓ Xuống", width: 90, height: 32, tabIndex: 3);
        _rotateBtn = UiTheme.CreateSecondaryButton("↻ Xoay +90°", width: 106, height: 32, tabIndex: 4);
        _deleteBtn = UiTheme.CreateSecondaryButton("Xóa trang", width: 92, height: 32, tabIndex: 5);
        _resetBtn = UiTheme.CreateSecondaryButton("Đặt lại", width: 80, height: 32, tabIndex: 6);
        foreach (var b in new[] { _upBtn, _downBtn, _rotateBtn, _deleteBtn, _resetBtn }) b.Margin = new Padding(0, 0, 8, 0);

        _upBtn.Click += (_, _) => MoveSelected(-1);
        _downBtn.Click += (_, _) => MoveSelected(+1);
        _rotateBtn.Click += (_, _) => RotateSelected();
        _deleteBtn.Click += (_, _) => DeleteSelected();
        _resetBtn.Click += (_, _) => ResetToOriginal();
        row1Flow.Controls.AddRange([_upBtn, _downBtn, _rotateBtn, _deleteBtn, _resetBtn]);

        _rangeBox = new TextBox
        {
            Name = "PageRangeTextBox",
            Width = 110,
            PlaceholderText = "vd: 1-5, 8",
            Margin = new Padding(0, 4, 6, 0),
            TabIndex = 7
        };
        _applyRangeBtn = UiTheme.CreateSecondaryButton("Lọc giữ", width: 82, height: 30, tabIndex: 8);
        _applyRangeBtn.Name = "ApplyRangeButton";
        _applyRangeBtn.Margin = new Padding(0, 0, 20, 0);
        _applyRangeBtn.Click += (_, _) => ApplyPageRangeFilter();

        _splitLimitCombo = new ComboBox
        {
            Name = "SplitLimitCombo",
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 96,
            Margin = new Padding(0, 3, 6, 0),
            TabIndex = 9
        };
        _splitLimitCombo.Items.AddRange(["< 1 MB", "< 2 MB", "< 5 MB"]);
        _splitLimitCombo.SelectedIndex = 1;

        _splitBtn = UiTheme.CreateSecondaryButton("Chia phần", width: 94, height: 30, tabIndex: 10);
        _splitBtn.Name = "SplitPdfButton";
        _splitBtn.Margin = new Padding(0);
        _splitBtn.Click += async (_, _) => await SplitBySizeAsync();

        row2Flow.Controls.Add(new Label { Text = "Dải trang:", AutoSize = true, Font = new Font("Segoe UI", 9f, FontStyle.Bold), Margin = new Padding(0, 7, 6, 0) });
        row2Flow.Controls.Add(_rangeBox);
        row2Flow.Controls.Add(_applyRangeBtn);
        row2Flow.Controls.Add(new Label { Text = "Chia nhỏ:", AutoSize = true, Font = new Font("Segoe UI", 9f, FontStyle.Bold), Margin = new Padding(0, 7, 6, 0) });
        row2Flow.Controls.Add(_splitLimitCombo);
        row2Flow.Controls.Add(_splitBtn);

        toolsRows.Controls.Add(row1Flow, 0, 0);
        toolsRows.Controls.Add(row2Flow, 0, 1);
        toolsCard.Controls.Add(toolsRows);
        body.Controls.Add(toolsCard, 0, 1);

        // 3. Thumbnail canvas
        var canvasCard = new Panel
        {
            Dock = DockStyle.Fill,
            MinimumSize = new Size(0, 260),
            BackColor = UiTheme.BgCard,
            Padding = new Padding(6),
            Margin = new Padding(0, 0, 0, 10)
        };
        canvasCard.Paint += (_, e) =>
        {
            using var pen = new Pen(UiTheme.BorderSubtle, 1f);
            e.Graphics.DrawRectangle(pen, 0, 0, canvasCard.ClientSize.Width - 1, canvasCard.ClientSize.Height - 1);
        };

        var canvasHost = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };

        _thumbList = new ImageList
        {
            ImageSize = new Size(104, 138),
            ColorDepth = ColorDepth.Depth32Bit
        };
        _pageListView = new ListView
        {
            Name = "ReorderPagesListView",
            Dock = DockStyle.Fill,
            View = View.LargeIcon,
            LargeImageList = _thumbList,
            MultiSelect = false,
            BackColor = Color.White,
            BorderStyle = BorderStyle.None,
            AllowDrop = true,
            TabIndex = 11
        };
        _pageListView.SelectedIndexChanged += (_, _) => RefreshButtons();
        _pageListView.KeyDown += HandleListKeyDown;
        _pageListView.ItemDrag += (_, e) =>
        {
            if (_isBusy || e.Item is not ListViewItem lvi) return;
            _dragSourceIndex = lvi.Index;
            _pageListView.DoDragDrop(lvi, DragDropEffects.Move);
        };

        _emptyHintPanel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(250, 251, 253),
            AllowDrop = true
        };
        _emptyHintPanel.Controls.Add(new Label
        {
            Text = "Thả file PDF vào đây\nhoặc bấm \"Chọn PDF...\" ở trên",
            ForeColor = UiTheme.TextMuted,
            Font = new Font("Segoe UI", 10.5f),
            TextAlign = ContentAlignment.MiddleCenter,
            Dock = DockStyle.Fill
        });

        canvasHost.Controls.Add(_pageListView);
        canvasHost.Controls.Add(_emptyHintPanel);
        _emptyHintPanel.BringToFront();
        canvasCard.Controls.Add(canvasHost);
        body.Controls.Add(canvasCard, 0, 2);

        // 4. Save row
        var saveRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            Margin = new Padding(0, 0, 0, 6),
            BackColor = UiTheme.BgWindow
        };
        saveRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        saveRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _saveBtn = UiTheme.CreatePrimaryButton("Lưu bản PDF mới", height: 42, tabIndex: 12);
        _saveBtn.Name = "SaveReorderedPdfButton";
        _saveBtn.Dock = DockStyle.Fill;
        _saveBtn.Enabled = false;
        _saveBtn.Click += async (_, _) => await SaveWithDialogAsync();

        _cancelBtn = UiTheme.CreateSecondaryButton("Hủy", width: 92, height: 42, tabIndex: 13);
        _cancelBtn.Visible = false;
        _cancelBtn.Margin = new Padding(10, 0, 0, 0);
        _cancelBtn.Click += (_, _) => _workCts?.Cancel();

        saveRow.Controls.Add(_saveBtn, 0, 0);
        saveRow.Controls.Add(_cancelBtn, 1, 0);
        body.Controls.Add(saveRow, 0, 3);

        // 5. Progress + status
        var progPanel = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, BackColor = UiTheme.BgWindow };
        progPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        _progressBar = new ProgressBar { Dock = DockStyle.Top, Height = 6, Style = ProgressBarStyle.Marquee, Visible = false, Margin = new Padding(0, 0, 0, 4) };
        _statusLabel = new Label { Text = DefaultHintText, ForeColor = UiTheme.TextMuted, AutoSize = true, Visible = true, Margin = new Padding(0, 0, 0, 4) };
        progPanel.Controls.Add(_progressBar);
        progPanel.Controls.Add(_statusLabel);
        body.Controls.Add(progPanel, 0, 4);

        // 6. Result banner
        _resultBanner = UiTheme.CreateBorderedCard(UiTheme.SuccessBg, UiTheme.SuccessBorder, new Padding(14), DockStyle.Fill);
        _resultBanner.Visible = false;
        var bannerLayout = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, BackColor = Color.Transparent };
        bannerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        _resultLabel = new Label
        {
            Name = "ReorderResultLabel",
            Text = string.Empty,
            ForeColor = UiTheme.SuccessText,
            Font = new Font("Segoe UI", 10f, FontStyle.Bold),
            AutoSize = true,
            UseMnemonic = false,
            Margin = new Padding(0, 0, 0, 10)
        };
        var actionsFlow = new FlowLayoutPanel { AutoSize = true, WrapContents = true, BackColor = Color.Transparent };
        _openFileBtn = UiTheme.CreateSecondaryButton("Mở file", width: 100, height: 34, tabIndex: 14);
        _openFileBtn.Margin = new Padding(0, 0, 8, 0);
        _openFileBtn.Click += (_, _) => UiTheme.SafeOpenOutputFile(this, _lastOutputPdf);

        _openFolderBtn = UiTheme.CreateSecondaryButton("Mở thư mục", width: 114, height: 34, tabIndex: 15);
        _openFolderBtn.Margin = new Padding(0, 0, 8, 0);
        _openFolderBtn.Click += (_, _) => UiTheme.SafeOpenFolderSelect(this, _lastOutputPdf ?? _lastSplitDir);

        _compressNextBtn = UiTheme.CreatePrimaryButton("Nén tiếp trong SizeFit", height: 34, tabIndex: 16);
        _compressNextBtn.Name = "CompressReorderedPdfButton";
        _compressNextBtn.AutoSize = true;
        _compressNextBtn.Padding = new Padding(12, 0, 12, 0);
        _compressNextBtn.Font = new Font("Segoe UI", 9.2f, FontStyle.Bold);
        _compressNextBtn.Click += (_, _) =>
        {
            ResultPdfToCompressPath = _lastOutputPdf;
            DialogResult = DialogResult.OK;
            Close();
        };

        actionsFlow.Controls.AddRange([_openFileBtn, _openFolderBtn, _compressNextBtn]);
        bannerLayout.Controls.Add(_resultLabel);
        bannerLayout.Controls.Add(actionsFlow);
        _resultBanner.Controls.Add(bannerLayout);
        body.Controls.Add(_resultBanner, 0, 5);

        Controls.Add(body);
        Controls.Add(headerBar);

        WireFileDragDrop(this);
        WireFileDragDrop(_emptyHintPanel);
        WireListDragDrop();

        Shown += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(initialPdfPath) && File.Exists(initialPdfPath))
            {
                LoadPdf(initialPdfPath);
            }
        };
        FormClosed += (_, _) =>
        {
            _thumbCts?.Cancel();
            _thumbCts?.Dispose();
            _workCts?.Cancel();
            _workCts?.Dispose();
        };
        RefreshButtons();
    }

    public bool LoadPdf(string pdfPath)
    {
        if (_isBusy) return false;

        _thumbCts?.Cancel();
        _thumbCts?.Dispose();
        _thumbCts = new CancellationTokenSource();

        var res = _service.InspectAndCountPages(pdfPath);
        if (!res.Success)
        {
            MessageBox.Show(this, res.Message, "Không mở được PDF", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        _sourcePdfPath = SafetyGuards.NormalizeFullPath(pdfPath);
        _originalPageCount = res.PageCount;
        _resultBanner.Visible = false;
        _fileInfoLabel.Text = $"{Path.GetFileName(_sourcePdfPath)} · {res.PageCount} trang";

        PopulateInitialPages();
        _ = LoadThumbnailsProgressiveAsync(_sourcePdfPath, res.PageCount, _thumbCts.Token);
        return true;
    }

    private void PopulateInitialPages()
    {
        _emptyHintPanel.Visible = false;
        _pages.Clear();
        _pageListView.BeginUpdate();
        try
        {
            _pageListView.Items.Clear();
            _thumbList.Images.Clear();

            for (int p = 1; p <= _originalPageCount; p++)
            {
                string key = $"p_{p}";
                using var placeholder = CreatePlaceholderThumb(p);
                _thumbList.Images.Add(key, placeholder);

                var slot = new PageSlot { OriginalPage = p, AddedRotation = 0, ImageKey = key };
                _pages.Add(slot);
                _pageListView.Items.Add(new ListViewItem(FormatPageLabel(p - 1, slot), key));
            }

            if (_pageListView.Items.Count > 0) _pageListView.Items[0].Selected = true;
        }
        finally
        {
            _pageListView.EndUpdate();
        }
        RefreshButtons();
    }

    private async Task LoadThumbnailsProgressiveAsync(string pdfPath, int count, CancellationToken ct)
    {
        _statusLabel.Text = $"Đang tạo ảnh xem trước (0/{count})...";

        try
        {
            for (int p = 1; p <= count; p++)
            {
                ct.ThrowIfCancellationRequested();
                using Bitmap thumb = await PdfReorderService.RenderPageThumbnailAsync(pdfPath, p, 104, ct);
                if (IsDisposed || ct.IsCancellationRequested) return;

                int addedRot = _pages.FirstOrDefault(s => s.OriginalPage == p)?.AddedRotation ?? 0;
                if (addedRot == 90) thumb.RotateFlip(RotateFlipType.Rotate90FlipNone);
                else if (addedRot == 180) thumb.RotateFlip(RotateFlipType.Rotate180FlipNone);
                else if (addedRot == 270) thumb.RotateFlip(RotateFlipType.Rotate270FlipNone);

                string key = $"p_{p}";
                int imgIdx = _thumbList.Images.IndexOfKey(key);
                if (imgIdx >= 0)
                {
                    using var fitted = FitIntoThumbCanvas(thumb, 104, 138);
                    _thumbList.Images[imgIdx] = (Image)fitted.Clone();
                }

                if (p % 4 == 0 || p == count)
                {
                    _pageListView.Invalidate();
                    _statusLabel.Text = p < count ? $"Đang tạo ảnh xem trước ({p}/{count})..." : DefaultHintText;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch { if (!IsDisposed) _statusLabel.Text = DefaultHintText; }
    }

    private static Bitmap CreatePlaceholderThumb(int pageNum)
    {
        var bmp = new Bitmap(104, 138);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.FromArgb(248, 250, 252));
        using var pen = new Pen(UiTheme.BorderSubtle);
        g.DrawRectangle(pen, 0, 0, 103, 137);
        using var f = new Font("Segoe UI", 11f, FontStyle.Bold);
        using var b = new SolidBrush(UiTheme.TextMuted);
        var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString($"Tr. {pageNum}", f, b, new RectangleF(0, 0, 104, 138), sf);
        return bmp;
    }

    private static Bitmap FitIntoThumbCanvas(Image src, int cw, int ch)
    {
        var bmp = new Bitmap(cw, ch);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.White);
        double scale = Math.Min((cw - 4.0) / src.Width, (ch - 4.0) / src.Height);
        int w = Math.Max(1, (int)Math.Round(src.Width * scale));
        int h = Math.Max(1, (int)Math.Round(src.Height * scale));
        g.DrawImage(src, (cw - w) / 2, (ch - h) / 2, w, h);
        using var pen = new Pen(UiTheme.BorderSubtle);
        g.DrawRectangle(pen, 0, 0, cw - 1, ch - 1);
        return bmp;
    }

    private void WireFileDragDrop(Control ctrl)
    {
        ctrl.DragEnter += (_, e) =>
        {
            if (!_isBusy && e.Data?.GetDataPresent(DataFormats.FileDrop) == true) e.Effect = DragDropEffects.Copy;
            else e.Effect = DragDropEffects.None;
        };
        ctrl.DragDrop += (_, e) =>
        {
            if (!_isBusy && e.Data?.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
                LoadPdf(files[0]);
        };
    }

    private void WireListDragDrop()
    {
        _pageListView.DragEnter += (_, e) =>
        {
            if (_isBusy) { e.Effect = DragDropEffects.None; return; }
            if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true) e.Effect = DragDropEffects.Copy;
            else if (e.Data?.GetDataPresent(typeof(ListViewItem)) == true) e.Effect = DragDropEffects.Move;
            else e.Effect = DragDropEffects.None;
        };
        _pageListView.DragOver += (_, e) =>
        {
            if (_isBusy) { e.Effect = DragDropEffects.None; return; }
            if (e.Data?.GetDataPresent(typeof(ListViewItem)) == true) e.Effect = DragDropEffects.Move;
        };
        _pageListView.DragDrop += (_, e) =>
        {
            if (_isBusy) return;
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            {
                LoadPdf(files[0]);
                return;
            }
            if (e.Data?.GetDataPresent(typeof(ListViewItem)) == true && _dragSourceIndex >= 0)
            {
                Point pt = _pageListView.PointToClient(new Point(e.X, e.Y));
                ListViewItem? targetItem = _pageListView.GetItemAt(pt.X, pt.Y);
                int targetIndex = targetItem is not null ? targetItem.Index : _pages.Count - 1;
                MoveItemTo(_dragSourceIndex, targetIndex);
                _dragSourceIndex = -1;
            }
        };
    }

    private void HandleListKeyDown(object? sender, KeyEventArgs e)
    {
        if (_isBusy) return;
        if (e.Alt && e.KeyCode == Keys.Up) { MoveSelected(-1); e.Handled = true; }
        else if (e.Alt && e.KeyCode == Keys.Down) { MoveSelected(+1); e.Handled = true; }
        else if (e.KeyCode == Keys.R) { RotateSelected(); e.Handled = true; }
        else if (e.KeyCode == Keys.Delete) { DeleteSelected(); e.Handled = true; }
    }

    private void PickPdfDialog()
    {
        using var dlg = new OpenFileDialog { Title = "Chọn file PDF cần chỉnh trang", Filter = "File PDF (*.pdf)|*.pdf" };
        if (dlg.ShowDialog(this) == DialogResult.OK) LoadPdf(dlg.FileName);
    }

    private void MoveSelected(int delta)
    {
        if (_pageListView.SelectedIndices.Count == 0) return;
        int idx = _pageListView.SelectedIndices[0];
        MoveItemTo(idx, idx + delta);
    }

    private void MoveItemTo(int fromIndex, int toIndex)
    {
        if (fromIndex < 0 || fromIndex >= _pages.Count || toIndex < 0 || toIndex >= _pages.Count || fromIndex == toIndex)
            return;

        var slot = _pages[fromIndex];
        _pages.RemoveAt(fromIndex);
        _pages.Insert(toIndex, slot);

        var lvi = _pageListView.Items[fromIndex];
        _pageListView.Items.RemoveAt(fromIndex);
        _pageListView.Items.Insert(toIndex, lvi);
        RefreshAllLabels();
        lvi.Selected = true;
        _pageListView.EnsureVisible(toIndex);
        RefreshButtons();
    }

    private void RotateSelected()
    {
        if (_pageListView.SelectedIndices.Count == 0) return;
        int idx = _pageListView.SelectedIndices[0];
        var slot = _pages[idx];
        slot.AddedRotation = (slot.AddedRotation + 90) % 360;

        int imgIdx = _thumbList.Images.IndexOfKey(slot.ImageKey);
        if (imgIdx >= 0)
        {
            using var cur = new Bitmap(_thumbList.Images[imgIdx]);
            cur.RotateFlip(RotateFlipType.Rotate90FlipNone);
            using var fitted = FitIntoThumbCanvas(cur, 104, 138);
            _thumbList.Images[imgIdx] = (Image)fitted.Clone();
        }
        _pageListView.Items[idx].Text = FormatPageLabel(idx, slot);
        _pageListView.Invalidate();
    }

    private void DeleteSelected()
    {
        if (_pages.Count <= 1 || _pageListView.SelectedIndices.Count == 0) return;
        int idx = _pageListView.SelectedIndices[0];
        _pages.RemoveAt(idx);
        _pageListView.Items.RemoveAt(idx);
        RefreshAllLabels();
        if (_pageListView.Items.Count > 0)
        {
            _pageListView.Items[Math.Min(idx, _pageListView.Items.Count - 1)].Selected = true;
        }
        RefreshButtons();
    }

    private void ApplyPageRangeFilter()
    {
        if (_sourcePdfPath is null || _originalPageCount <= 0) return;
        try
        {
            var selected = PdfReorderService.ParsePageRangeSelection(_rangeBox.Text, _originalPageCount);
            var mapByOrig = _pages.GroupBy(p => p.OriginalPage).ToDictionary(g => g.Key, g => g.First());

            var newSlots = new List<PageSlot>(selected.Count);
            foreach (int origNum in selected)
            {
                if (mapByOrig.TryGetValue(origNum, out var existing))
                {
                    newSlots.Add(new PageSlot
                    {
                        OriginalPage = origNum,
                        AddedRotation = existing.AddedRotation,
                        ImageKey = existing.ImageKey
                    });
                }
                else
                {
                    newSlots.Add(new PageSlot { OriginalPage = origNum, AddedRotation = 0, ImageKey = $"p_{origNum}" });
                }
            }

            _pages.Clear();
            _pages.AddRange(newSlots);
            _pageListView.Items.Clear();
            for (int i = 0; i < _pages.Count; i++)
            {
                _pageListView.Items.Add(new ListViewItem(FormatPageLabel(i, _pages[i]), _pages[i].ImageKey));
            }
            if (_pageListView.Items.Count > 0) _pageListView.Items[0].Selected = true;
            RefreshButtons();
        }
        catch (FormatException ex)
        {
            MessageBox.Show(this, ex.Message, "Dải trang chưa hợp lệ", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void ResetToOriginal()
    {
        if (_sourcePdfPath is null) return;
        _rangeBox.Text = string.Empty;
        LoadPdf(_sourcePdfPath);
    }

    private void RefreshAllLabels()
    {
        for (int i = 0; i < _pages.Count; i++)
        {
            _pageListView.Items[i].Text = FormatPageLabel(i, _pages[i]);
        }
    }

    private static string FormatPageLabel(int pos0, PageSlot slot)
    {
        string rot = slot.AddedRotation > 0 ? $" · +{slot.AddedRotation}°" : string.Empty;
        return $"#{pos0 + 1} (gốc {slot.OriginalPage}{rot})";
    }

    private async Task SplitBySizeAsync()
    {
        if (_isBusy || _sourcePdfPath is null) return;
        long maxBytes = _splitLimitCombo.SelectedIndex switch
        {
            0 => 1_000_000L,
            2 => 5_000_000L,
            _ => 2_000_000L
        };

        string defaultOutDir = Path.Combine(
            Path.GetDirectoryName(_sourcePdfPath) ?? Environment.CurrentDirectory,
            Path.GetFileNameWithoutExtension(_sourcePdfPath) + "_Split");

        using var fbd = new FolderBrowserDialog
        {
            Description = "Chọn thư mục lưu các phần PDF sau khi chia",
            SelectedPath = Path.GetDirectoryName(_sourcePdfPath) ?? Environment.CurrentDirectory,
            ShowNewFolderButton = true
        };
        if (fbd.ShowDialog(this) != DialogResult.OK) return;

        string targetDir = string.IsNullOrWhiteSpace(fbd.SelectedPath) ? defaultOutDir : fbd.SelectedPath;
        await SplitToDirectoryAsync(targetDir, maxBytes);
    }

    internal async Task<PdfSplitResult> SplitToDirectoryAsync(string outputDir, long maxBytesPerPart)
    {
        if (_sourcePdfPath is null)
        {
            return new PdfSplitResult(false, [], "Chưa chọn file PDF.");
        }

        string src = _sourcePdfPath;
        _workCts?.Dispose();
        _workCts = new CancellationTokenSource();
        CancellationToken ct = _workCts.Token;

        SetBusy(true);
        _resultBanner.Visible = false;
        _progressBar.Visible = true;
        _statusLabel.Visible = true;
        _statusLabel.Text = "Đang chia nhỏ PDF theo dung lượng...";

        var progress = new Progress<FitProgress>(p =>
        {
            if (!IsDisposed) _statusLabel.Text = p.Message;
        });

        try
        {
            PdfSplitResult res = await Task.Run(
                () => _service.SplitPdfByMaxBytes(src, maxBytesPerPart, outputDir, progress, ct), ct);
            if (!IsDisposed)
            {
                if (res.Success)
                {
                    _lastOutputPdf = null;
                    _lastSplitDir = outputDir;
                    _openFileBtn.Visible = false;
                    _compressNextBtn.Visible = false;
                    _openFolderBtn.Visible = true;
                    _resultLabel.Text = $"Đã tách thành {res.Parts.Count} file trong {Path.GetFileName(outputDir)}";
                    _resultBanner.Visible = true;
                }
                else
                {
                    MessageBox.Show(this, res.Message, "SizeFit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            return res;
        }
        finally
        {
            if (!IsDisposed) SetBusy(false);
        }
    }

    private async Task SaveWithDialogAsync()
    {
        if (_isBusy || _sourcePdfPath is null || _pages.Count == 0) return;

        string dir = Path.GetDirectoryName(_sourcePdfPath) ?? Environment.CurrentDirectory;
        string defaultName = Path.GetFileNameWithoutExtension(_sourcePdfPath) + ".pages.pdf";
        using var sfd = new SaveFileDialog
        {
            Title = "Lưu file PDF mới (không ghi đè file gốc)",
            Filter = "File PDF (*.pdf)|*.pdf",
            InitialDirectory = dir,
            FileName = defaultName,
            OverwritePrompt = false
        };
        if (sfd.ShowDialog(this) != DialogResult.OK) return;

        await SaveToPathAsync(sfd.FileName);
    }

    internal async Task<PdfReorderSaveResult> SaveToPathAsync(string? targetPath)
    {
        if (_sourcePdfPath is null || _pages.Count == 0)
        {
            return new PdfReorderSaveResult(false, null, null, 0, "Chưa có trang PDF nào.");
        }

        var specs = _pages.Select(p => new PdfPageOrderSpec(p.OriginalPage, p.AddedRotation)).ToList();
        string srcPath = _sourcePdfPath;

        _workCts?.Dispose();
        _workCts = new CancellationTokenSource();
        CancellationToken ct = _workCts.Token;

        SetBusy(true);
        _resultBanner.Visible = false;
        _progressBar.Visible = true;
        _statusLabel.Visible = true;
        _statusLabel.Text = "Đang xuất file PDF mới qua qpdf...";

        try
        {
            PdfReorderSaveResult res = await Task.Run(
                () => _service.SaveReordered(srcPath, specs, targetPath, ct), ct);
            if (!IsDisposed)
            {
                if (res.Success && res.OutputPath is not null)
                {
                    _lastOutputPdf = res.OutputPath;
                    _lastSplitDir = null;
                    _openFileBtn.Visible = true;
                    _openFolderBtn.Visible = true;
                    _compressNextBtn.Visible = true;
                    _resultLabel.Text = $"Đã lưu {Path.GetFileName(res.OutputPath)} ({res.PageCount} trang · {UiTheme.FormatMb(res.OutputBytes ?? 0)})";
                    _resultBanner.Visible = true;
                }
                else
                {
                    MessageBox.Show(this, res.Message, "SizeFit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            return res;
        }
        finally
        {
            if (!IsDisposed) SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        _isBusy = busy;
        _cancelBtn.Visible = busy;
        _progressBar.Visible = busy;
        if (!busy) _statusLabel.Text = DefaultHintText;
        RefreshButtons();
    }

    private void RefreshButtons()
    {
        bool hasPages = _pages.Count > 0;
        int sel = _pageListView.SelectedIndices.Count > 0 ? _pageListView.SelectedIndices[0] : -1;

        _pickPdfBtn.Enabled = !_isBusy;
        _upBtn.Enabled = !_isBusy && sel > 0;
        _downBtn.Enabled = !_isBusy && sel >= 0 && sel < _pages.Count - 1;
        _rotateBtn.Enabled = !_isBusy && sel >= 0;
        _deleteBtn.Enabled = !_isBusy && sel >= 0 && _pages.Count > 1;
        _resetBtn.Enabled = !_isBusy && _sourcePdfPath is not null;
        _rangeBox.Enabled = !_isBusy && _sourcePdfPath is not null;
        _applyRangeBtn.Enabled = !_isBusy && _sourcePdfPath is not null;
        _splitLimitCombo.Enabled = !_isBusy && _sourcePdfPath is not null;
        _splitBtn.Enabled = !_isBusy && _sourcePdfPath is not null;
        _saveBtn.Enabled = !_isBusy && hasPages;
        _saveBtn.Text = hasPages ? $"Lưu bản PDF mới ({_pages.Count} trang)" : "Lưu bản PDF mới";
        _saveBtn.BackColor = _saveBtn.Enabled ? UiTheme.BrandBlue : Color.FromArgb(164, 178, 198);
    }
}
