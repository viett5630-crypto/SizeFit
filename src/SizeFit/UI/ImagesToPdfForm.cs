using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using SizeFit.Core;

namespace SizeFit.UI;

public sealed class ImagesToPdfForm : Form
{
    private readonly ImageToPdfService _service = new();
    private readonly List<ImageMergeItem> _items = [];
    private CancellationTokenSource? _cts;
    private bool _isBusy;
    private string? _lastOutputPdf;
    private int _dragSourceIndex = -1;

    public string? ResultPdfToCompressPath { get; private set; }

    private readonly Panel _emptyHintPanel;
    private readonly ListView _listView;
    private readonly ImageList _thumbList;
    private readonly Button _addBtn;
    private readonly Button _upBtn;
    private readonly Button _downBtn;
    private readonly Button _removeBtn;
    private readonly Button _clearBtn;

    private readonly ComboBox _pageSizeCombo;
    private readonly ComboBox _marginCombo;
    private readonly ComboBox _outputPresetCombo;

    private readonly Button _buildBtn;
    private readonly Button _cancelBtn;
    private readonly ProgressBar _progressBar;
    private readonly Label _statusLabel;

    private readonly Panel _resultBanner;
    private readonly Label _resultLabel;
    private readonly Button _openFileBtn;
    private readonly Button _openFolderBtn;
    private readonly Button _compressNextBtn;

    public ImagesToPdfForm()
    {
        Text = "SizeFit · Ghép ảnh thành PDF";
        BackColor = UiTheme.BgWindow;
        ForeColor = UiTheme.TextPrimary;
        Font = new Font("Segoe UI", 9.5f);
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(740, 600);
        Size = new Size(780, 640);
        AllowDrop = true;

        var headerBar = UiTheme.CreateHeaderBar(
            "Ghép nhiều ảnh thành PDF",
            "Hỗ trợ JPG, PNG, BMP, GIF, TIFF nhiều trang · Kéo thả trực tiếp trong danh sách để đổi thứ tự");

        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            Padding = new Padding(22, 16, 22, 18),
            BackColor = UiTheme.BgWindow
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // 1. Main list + toolbar
        var listCard = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.BgCard,
            Padding = new Padding(1),
            Margin = new Padding(0, 0, 0, 12)
        };
        listCard.Paint += (_, e) =>
        {
            using var pen = new Pen(UiTheme.BorderSubtle, 1f);
            e.Graphics.DrawRectangle(pen, 0, 0, listCard.ClientSize.Width - 1, listCard.ClientSize.Height - 1);
        };

        var middle = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            BackColor = UiTheme.BgCard,
            Padding = new Padding(10)
        };
        middle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        middle.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var listHost = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.BgCard };

        _thumbList = new ImageList
        {
            ImageSize = new Size(56, 56),
            ColorDepth = ColorDepth.Depth32Bit
        };

        _listView = new ListView
        {
            Name = "MergeImagesListView",
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            SmallImageList = _thumbList,
            BackColor = Color.White,
            BorderStyle = BorderStyle.None,
            AllowDrop = true,
            TabIndex = 1
        };
        _listView.Columns.Add("Ảnh", 295);
        _listView.Columns.Add("Kích thước", 110);
        _listView.Columns.Add("Ghi chú", 145);
        _listView.SelectedIndexChanged += (_, _) => RefreshButtons();
        _listView.KeyDown += HandleListKeyDown;
        _listView.ItemDrag += (_, e) =>
        {
            if (_isBusy || e.Item is not ListViewItem lvi) return;
            _dragSourceIndex = lvi.Index;
            _listView.DoDragDrop(lvi, DragDropEffects.Move);
        };

        _emptyHintPanel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(250, 251, 253),
            AllowDrop = true
        };
        var emptyLabel = new Label
        {
            Text = "Thả nhiều ảnh vào đây\nhoặc bấm \"+ Thêm ảnh\" bên phải",
            ForeColor = UiTheme.TextMuted,
            Font = new Font("Segoe UI", 10.5f),
            TextAlign = ContentAlignment.MiddleCenter,
            Dock = DockStyle.Fill
        };
        _emptyHintPanel.Controls.Add(emptyLabel);

        listHost.Controls.Add(_listView);
        listHost.Controls.Add(_emptyHintPanel);
        _emptyHintPanel.BringToFront();

        var sidePanel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            Margin = new Padding(12, 0, 0, 0),
            BackColor = UiTheme.BgCard
        };

        _addBtn = UiTheme.CreatePrimaryButton("+ Thêm ảnh", height: 36, tabIndex: 2);
        _addBtn.Width = 114;
        _addBtn.Margin = new Padding(0, 0, 0, 10);

        _upBtn = UiTheme.CreateSecondaryButton("↑ Lên", width: 114, height: 34, tabIndex: 3);
        _downBtn = UiTheme.CreateSecondaryButton("↓ Xuống", width: 114, height: 34, tabIndex: 4);
        _removeBtn = UiTheme.CreateSecondaryButton("Xóa ảnh", width: 114, height: 34, tabIndex: 5);
        _clearBtn = UiTheme.CreateSecondaryButton("Xóa hết", width: 114, height: 34, tabIndex: 6);
        foreach (var b in new[] { _upBtn, _downBtn, _removeBtn, _clearBtn }) b.Margin = new Padding(0, 0, 0, 8);

        _addBtn.Click += (_, _) => PickImages();
        _upBtn.Click += (_, _) => MoveSelected(-1);
        _downBtn.Click += (_, _) => MoveSelected(+1);
        _removeBtn.Click += (_, _) => RemoveSelected();
        _clearBtn.Click += (_, _) => ClearAll();

        sidePanel.Controls.AddRange([_addBtn, _upBtn, _downBtn, _removeBtn, _clearBtn]);
        middle.Controls.Add(listHost, 0, 0);
        middle.Controls.Add(sidePanel, 1, 0);
        listCard.Controls.Add(middle);
        body.Controls.Add(listCard, 0, 0);

        // 2. Options card
        var optsCard = UiTheme.CreateBorderedCard(UiTheme.BgCard, UiTheme.BorderSubtle, new Padding(14, 10, 14, 10));
        optsCard.Margin = new Padding(0, 0, 0, 12);
        var optsGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 6,
            BackColor = UiTheme.BgCard
        };
        optsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        optsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34f));
        optsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        optsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30f));
        optsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        optsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36f));

        _pageSizeCombo = new ComboBox { Name = "PageSizeCombo", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, TabIndex = 7, Margin = new Padding(6, 2, 14, 0) };
        _pageSizeCombo.Items.AddRange(["A4 dọc", "A4 ngang", "Vừa khít ảnh"]);
        _pageSizeCombo.SelectedIndex = 0;

        _marginCombo = new ComboBox { Name = "MarginCombo", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, TabIndex = 8, Margin = new Padding(6, 2, 14, 0) };
        _marginCombo.Items.AddRange(["10 mm", "0 mm (tràn lề)", "15 mm"]);
        _marginCombo.SelectedIndex = 0;

        _outputPresetCombo = new ComboBox { Name = "MergeOutputPresetCombo", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, TabIndex = 9, Margin = new Padding(6, 2, 0, 0) };
        _outputPresetCombo.Items.AddRange(["Chất lượng cao", "Nhẹ (dưới 2 MB)", "Siêu nhẹ (dưới 1 MB)"]);
        _outputPresetCombo.SelectedIndex = 0;

        optsGrid.Controls.Add(new Label { Text = "Khổ trang:", AutoSize = true, Anchor = AnchorStyles.Left, Font = new Font("Segoe UI", 9.2f, FontStyle.Bold), Margin = new Padding(0, 4, 0, 0) }, 0, 0);
        optsGrid.Controls.Add(_pageSizeCombo, 1, 0);
        optsGrid.Controls.Add(new Label { Text = "Lề:", AutoSize = true, Anchor = AnchorStyles.Left, Font = new Font("Segoe UI", 9.2f, FontStyle.Bold), Margin = new Padding(0, 4, 0, 0) }, 2, 0);
        optsGrid.Controls.Add(_marginCombo, 3, 0);
        optsGrid.Controls.Add(new Label { Text = "Đầu ra:", AutoSize = true, Anchor = AnchorStyles.Left, Font = new Font("Segoe UI", 9.2f, FontStyle.Bold), Margin = new Padding(0, 4, 0, 0) }, 4, 0);
        optsGrid.Controls.Add(_outputPresetCombo, 5, 0);

        optsCard.Controls.Add(optsGrid);
        body.Controls.Add(optsCard, 0, 1);

        // 3. Build row
        var buildRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            Margin = new Padding(0, 0, 0, 8),
            BackColor = UiTheme.BgWindow
        };
        buildRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        buildRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _buildBtn = UiTheme.CreatePrimaryButton("Tạo file PDF", height: 44, tabIndex: 10);
        _buildBtn.Name = "BuildPdfButton";
        _buildBtn.Dock = DockStyle.Fill;
        _buildBtn.Enabled = false;
        _buildBtn.Click += async (_, _) => await BuildPdfAsync();

        _cancelBtn = UiTheme.CreateSecondaryButton("Hủy", width: 92, height: 44, tabIndex: 11);
        _cancelBtn.Visible = false;
        _cancelBtn.Margin = new Padding(10, 0, 0, 0);
        _cancelBtn.Click += (_, _) => _cts?.Cancel();

        buildRow.Controls.Add(_buildBtn, 0, 0);
        buildRow.Controls.Add(_cancelBtn, 1, 0);
        body.Controls.Add(buildRow, 0, 2);

        // 4. Progress bar + status
        var progPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 1,
            BackColor = UiTheme.BgWindow,
            Margin = new Padding(0)
        };
        progPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        _progressBar = new ProgressBar
        {
            Dock = DockStyle.Top,
            Height = 6,
            Style = ProgressBarStyle.Marquee,
            Visible = false,
            Margin = new Padding(0, 0, 0, 4)
        };
        _statusLabel = new Label
        {
            Text = string.Empty,
            ForeColor = UiTheme.TextMuted,
            AutoSize = true,
            Visible = false,
            Margin = new Padding(0, 0, 0, 6)
        };
        progPanel.Controls.Add(_progressBar);
        progPanel.Controls.Add(_statusLabel);
        body.Controls.Add(progPanel, 0, 3);

        // 5. Result banner
        _resultBanner = UiTheme.CreateBorderedCard(UiTheme.SuccessBg, UiTheme.SuccessBorder, new Padding(14));
        _resultBanner.Visible = false;
        _resultBanner.Margin = new Padding(0, 4, 0, 0);

        var bannerLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 1,
            BackColor = Color.Transparent
        };
        bannerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        _resultLabel = new Label
        {
            Name = "MergeResultLabel",
            Text = string.Empty,
            ForeColor = UiTheme.SuccessText,
            Font = new Font("Segoe UI", 10f, FontStyle.Bold),
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 10)
        };
        var actionsFlow = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = true,
            BackColor = Color.Transparent,
            Margin = new Padding(0)
        };
        _openFileBtn = UiTheme.CreateSecondaryButton("Mở file", width: 100, height: 34, tabIndex: 12);
        _openFileBtn.Margin = new Padding(0, 0, 8, 0);
        _openFileBtn.Click += (_, _) => UiTheme.SafeOpenOutputFile(this, _lastOutputPdf);

        _openFolderBtn = UiTheme.CreateSecondaryButton("Mở thư mục", width: 114, height: 34, tabIndex: 13);
        _openFolderBtn.Margin = new Padding(0, 0, 8, 0);
        _openFolderBtn.Click += (_, _) => UiTheme.SafeOpenFolderSelect(this, _lastOutputPdf);

        _compressNextBtn = UiTheme.CreatePrimaryButton("Nén tiếp trong SizeFit", height: 34, tabIndex: 14);
        _compressNextBtn.Name = "CompressMergedPdfButton";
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
        body.Controls.Add(_resultBanner, 0, 4);

        Controls.Add(body);
        Controls.Add(headerBar);

        WireDragDrop(this);
        WireDragDrop(_emptyHintPanel);
        WireListViewDragDrop();
        FormClosed += (_, _) =>
        {
            _cts?.Cancel();
            _cts?.Dispose();
        };
        RefreshButtons();
    }

    public void AddImagePaths(IEnumerable<string> paths)
    {
        if (_isBusy) return;
        var errors = new List<string>();
        foreach (string path in paths)
        {
            if (!ImageToPdfService.IsSupportedImage(path))
            {
                errors.Add($"{Path.GetFileName(path)}: định dạng chưa hỗ trợ.");
                continue;
            }
            try
            {
                var inspected = ImageToPdfService.InspectImageFile(path);
                foreach (var item in inspected)
                {
                    AddItemToUi(item);
                }
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(path)}: {ex.Message}");
            }
        }
        RefreshButtons();

        if (errors.Count > 0)
        {
            MessageBox.Show(this, string.Join("\n", errors), "Không thêm được một số ảnh", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void AddItemToUi(ImageMergeItem item)
    {
        int idx = _items.Count;
        _items.Add(item);
        using var thumb = RenderThumbnail(item);
        string key = $"t_{Guid.NewGuid():N}";
        _thumbList.Images.Add(key, thumb);

        var lvi = new ListViewItem(item.DisplayName, key);
        lvi.SubItems.Add($"{item.Width}×{item.Height}");
        lvi.SubItems.Add(item.Note ?? string.Empty);
        _listView.Items.Add(lvi);
        if (idx == 0 && _listView.Items.Count > 0)
        {
            _listView.Items[0].Selected = true;
        }
    }

    private static Bitmap RenderThumbnail(ImageMergeItem item)
    {
        var canvas = new Bitmap(56, 56);
        using var g = Graphics.FromImage(canvas);
        g.Clear(Color.White);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;

        byte[] bytes = File.ReadAllBytes(item.FilePath);
        using var ms = new MemoryStream(bytes, writable: false);
        using var img = Image.FromStream(ms, useEmbeddedColorManagement: true, validateImageData: false);
        if (item.FrameIndex > 0)
        {
            var dim = new FrameDimension(img.FrameDimensionsList[0]);
            img.SelectActiveFrame(dim, item.FrameIndex);
        }
        else
        {
            PdfImageWriter.ApplyExifOrientation(img);
        }

        double scale = Math.Min(52.0 / img.Width, 52.0 / img.Height);
        int w = Math.Max(1, (int)Math.Round(img.Width * scale));
        int h = Math.Max(1, (int)Math.Round(img.Height * scale));
        g.DrawImage(img, (56 - w) / 2, (56 - h) / 2, w, h);
        using var pen = new Pen(UiTheme.BorderSubtle);
        g.DrawRectangle(pen, 0, 0, 55, 55);
        return canvas;
    }

    private void WireDragDrop(Control ctrl)
    {
        ctrl.DragEnter += (_, e) =>
        {
            if (!_isBusy && e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
                e.Effect = DragDropEffects.Copy;
            else
                e.Effect = DragDropEffects.None;
        };
        ctrl.DragDrop += (_, e) =>
        {
            if (!_isBusy && e.Data?.GetData(DataFormats.FileDrop) is string[] files)
                AddImagePaths(files);
        };
    }

    private void WireListViewDragDrop()
    {
        _listView.DragEnter += (_, e) =>
        {
            if (_isBusy) { e.Effect = DragDropEffects.None; return; }
            if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true) e.Effect = DragDropEffects.Copy;
            else if (e.Data?.GetDataPresent(typeof(ListViewItem)) == true) e.Effect = DragDropEffects.Move;
            else e.Effect = DragDropEffects.None;
        };
        _listView.DragOver += (_, e) =>
        {
            if (_isBusy) { e.Effect = DragDropEffects.None; return; }
            if (e.Data?.GetDataPresent(typeof(ListViewItem)) == true) e.Effect = DragDropEffects.Move;
        };
        _listView.DragDrop += (_, e) =>
        {
            if (_isBusy) return;
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] files)
            {
                AddImagePaths(files);
                return;
            }
            if (e.Data?.GetDataPresent(typeof(ListViewItem)) == true && _dragSourceIndex >= 0)
            {
                Point pt = _listView.PointToClient(new Point(e.X, e.Y));
                ListViewItem? targetItem = _listView.GetItemAt(pt.X, pt.Y);
                int targetIndex = targetItem is not null ? targetItem.Index : _items.Count - 1;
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
        else if (e.KeyCode == Keys.Delete) { RemoveSelected(); e.Handled = true; }
    }

    private void PickImages()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Chọn ảnh để ghép thành PDF",
            Filter = "Ảnh (*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff)|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff|Tất cả file (*.*)|*.*",
            Multiselect = true
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            AddImagePaths(dlg.FileNames);
        }
    }

    private void MoveSelected(int delta)
    {
        if (_listView.SelectedIndices.Count == 0) return;
        int idx = _listView.SelectedIndices[0];
        MoveItemTo(idx, idx + delta);
    }

    private void MoveItemTo(int fromIndex, int toIndex)
    {
        if (fromIndex < 0 || fromIndex >= _items.Count || toIndex < 0 || toIndex >= _items.Count || fromIndex == toIndex)
            return;

        var item = _items[fromIndex];
        _items.RemoveAt(fromIndex);
        _items.Insert(toIndex, item);

        var lvi = _listView.Items[fromIndex];
        _listView.Items.RemoveAt(fromIndex);
        _listView.Items.Insert(toIndex, lvi);
        lvi.Selected = true;
        _listView.Focus();
        RefreshButtons();
    }

    private void RemoveSelected()
    {
        if (_listView.SelectedIndices.Count == 0) return;
        int idx = _listView.SelectedIndices[0];
        _items.RemoveAt(idx);
        _listView.Items.RemoveAt(idx);
        if (_listView.Items.Count > 0)
        {
            _listView.Items[Math.Min(idx, _listView.Items.Count - 1)].Selected = true;
        }
        RefreshButtons();
    }

    private void ClearAll()
    {
        _items.Clear();
        _listView.Items.Clear();
        _thumbList.Images.Clear();
        _resultBanner.Visible = false;
        RefreshButtons();
    }

    private async Task BuildPdfAsync()
    {
        if (_isBusy || _items.Count == 0) return;

        string firstDir = Path.GetDirectoryName(_items[0].FilePath) ?? Environment.CurrentDirectory;
        string defaultName = Path.GetFileNameWithoutExtension(_items[0].FilePath) + ".merged.pdf";
        using var sfd = new SaveFileDialog
        {
            Title = "Lưu file PDF đã ghép",
            Filter = "File PDF (*.pdf)|*.pdf",
            InitialDirectory = firstDir,
            FileName = defaultName,
            OverwritePrompt = false
        };
        if (sfd.ShowDialog(this) != DialogResult.OK) return;

        await BuildPdfToPathAsync(sfd.FileName);
    }

    internal async Task<ImageMergeResult> BuildPdfToPathAsync(string targetPath)
    {
        var pageMode = _pageSizeCombo.SelectedIndex switch
        {
            1 => PdfPageSizeMode.A4Landscape,
            2 => PdfPageSizeMode.FitImage,
            _ => PdfPageSizeMode.A4Portrait
        };
        double marginMm = _marginCombo.SelectedIndex switch
        {
            1 => 0.0,
            2 => 15.0,
            _ => 10.0
        };
        long? autoLimitBytes = _outputPresetCombo.SelectedIndex switch
        {
            1 => 2_000_000L,
            2 => 1_000_000L,
            _ => null
        };

        var snapshot = _items.ToList();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        CancellationToken ct = _cts.Token;

        SetBusy(true);
        _resultBanner.Visible = false;
        _progressBar.Visible = true;
        _statusLabel.Visible = true;
        _statusLabel.Text = "Đang ghép ảnh thành PDF...";

        var progress = new Progress<FitProgress>(p =>
        {
            if (!IsDisposed) _statusLabel.Text = p.Message;
        });

        try
        {
            ImageMergeResult res = await Task.Run(() =>
            {
                var merged = _service.BuildPdf(snapshot, targetPath, pageMode, marginMm, progress, ct);
                if (!merged.Success || merged.OutputPath is null || autoLimitBytes is null)
                {
                    return merged;
                }

                if ((merged.OutputBytes ?? long.MaxValue) < autoLimitBytes.Value)
                {
                    return merged;
                }

                using var fit = new FitService();
                var fitRes = fit.Run(merged.OutputPath, autoLimitBytes.Value, progress, ct,
                    explicitOutputDirectory: Path.GetDirectoryName(merged.OutputPath));
                if (fitRes.IsSuccess && fitRes.UsableOutputPath is not null && File.Exists(fitRes.UsableOutputPath))
                {
                    try { File.Delete(merged.OutputPath); } catch { }
                    return merged with
                    {
                        OutputPath = fitRes.UsableOutputPath,
                        OutputBytes = fitRes.ResultBytes,
                        Message = $"Đã ghép và nén đạt dưới {UiTheme.FormatMb(autoLimitBytes.Value)}."
                    };
                }
                return merged;
            }, ct);

            if (!IsDisposed)
            {
                if (res.Success && res.OutputPath is not null)
                {
                    _lastOutputPdf = res.OutputPath;
                    _resultLabel.Text = $"Đã tạo {Path.GetFileName(res.OutputPath)} ({res.PageCount} trang · {UiTheme.FormatMb(res.OutputBytes ?? 0)})";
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
        if (!busy) _statusLabel.Visible = false;
        RefreshButtons();
    }

    private void RefreshButtons()
    {
        bool hasItems = _items.Count > 0;
        _emptyHintPanel.Visible = !hasItems;

        int sel = _listView.SelectedIndices.Count > 0 ? _listView.SelectedIndices[0] : -1;
        _addBtn.Enabled = !_isBusy;
        _upBtn.Enabled = !_isBusy && sel > 0;
        _downBtn.Enabled = !_isBusy && sel >= 0 && sel < _items.Count - 1;
        _removeBtn.Enabled = !_isBusy && sel >= 0;
        _clearBtn.Enabled = !_isBusy && hasItems;
        _pageSizeCombo.Enabled = !_isBusy;
        _marginCombo.Enabled = !_isBusy;
        _outputPresetCombo.Enabled = !_isBusy;
        _buildBtn.Enabled = !_isBusy && hasItems;
        _buildBtn.Text = hasItems ? $"Tạo file PDF ({_items.Count} ảnh)" : "Tạo file PDF";
        _buildBtn.BackColor = _buildBtn.Enabled ? UiTheme.BrandBlue : Color.FromArgb(164, 178, 198);
    }
}
