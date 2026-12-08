using System.Globalization;
using SizeFit.Core;

namespace SizeFit.UI;

public sealed class BatchCompressForm : Form
{
    private const long BytesPerDecimalMb = 1_000_000L;

    private enum PresetKind { Mb1, Mb2, Mb5, Custom }

    private readonly BatchFitService _service = new();
    private readonly List<string> _files = [];
    private PresetKind? _selectedPreset = PresetKind.Mb2;
    private CancellationTokenSource? _cts;
    private bool _isBusy;
    private string? _lastOutputDir;

    private readonly Panel _emptyHintPanel;
    private readonly ListView _listView;
    private readonly Button _addFilesBtn;
    private readonly Button _addFolderBtn;
    private readonly Button _removeBtn;
    private readonly Button _clearBtn;

    private readonly Button _preset1Btn;
    private readonly Button _preset2Btn;
    private readonly Button _preset5Btn;
    private readonly Button _presetCustomBtn;
    private readonly TextBox _customMbBox;
    private readonly Label _customValidationLabel;

    private readonly TextBox _outputDirBox;
    private readonly Button _browseOutDirBtn;

    private readonly Button _startBtn;
    private readonly Button _cancelBtn;
    private readonly ProgressBar _progressBar;
    private readonly Label _statusLabel;

    private readonly Panel _resultBanner;
    private readonly Label _resultLabel;
    private readonly Button _openOutDirBtn;

    public BatchCompressForm()
    {
        Text = "SizeFit · Nén hàng loạt";
        BackColor = UiTheme.BgWindow;
        ForeColor = UiTheme.TextPrimary;
        Font = new Font("Segoe UI", 9.5f);
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(760, 610);
        Size = new Size(800, 650);
        AllowDrop = true;

        var headerBar = UiTheme.CreateHeaderBar(
            "Nén nhiều file cùng lúc",
            "Kéo thả nhiều file hoặc cả thư mục (PDF, JPG, PNG) · Xuất sang thư mục riêng, không ghi đè file gốc");

        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 6,
            Padding = new Padding(22, 16, 22, 18),
            BackColor = UiTheme.BgWindow
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // 1. File list + buttons
        var listCard = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.BgCard, Padding = new Padding(1), Margin = new Padding(0, 0, 0, 12) };
        listCard.Paint += (_, e) =>
        {
            using var pen = new Pen(UiTheme.BorderSubtle, 1f);
            e.Graphics.DrawRectangle(pen, 0, 0, listCard.ClientSize.Width - 1, listCard.ClientSize.Height - 1);
        };

        var middle = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = UiTheme.BgCard, Padding = new Padding(10) };
        middle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        middle.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var listHost = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.BgCard };
        _listView = new ListView
        {
            Name = "BatchFilesListView",
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            BorderStyle = BorderStyle.None,
            BackColor = Color.White,
            TabIndex = 1
        };
        _listView.Columns.Add("Tên file", 240);
        _listView.Columns.Add("Gốc", 86);
        _listView.Columns.Add("Sau nén", 86);
        _listView.Columns.Add("Trạng thái", 160);
        _listView.SelectedIndexChanged += (_, _) => RefreshUi();

        _emptyHintPanel = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(250, 251, 253), AllowDrop = true };
        _emptyHintPanel.Controls.Add(new Label
        {
            Text = "Thả nhiều file hoặc thư mục vào đây\nhoặc bấm \"+ Thêm file\" / \"+ Thư mục\"",
            ForeColor = UiTheme.TextMuted,
            Font = new Font("Segoe UI", 10.5f),
            TextAlign = ContentAlignment.MiddleCenter,
            Dock = DockStyle.Fill
        });

        listHost.Controls.Add(_listView);
        listHost.Controls.Add(_emptyHintPanel);
        _emptyHintPanel.BringToFront();

        var sidePanel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(12, 0, 0, 0), BackColor = UiTheme.BgCard };
        _addFilesBtn = UiTheme.CreatePrimaryButton("+ Thêm file", height: 36, tabIndex: 2);
        _addFilesBtn.Width = 118;
        _addFilesBtn.Margin = new Padding(0, 0, 0, 8);
        _addFolderBtn = UiTheme.CreateSecondaryButton("+ Thư mục", width: 118, height: 34, tabIndex: 3);
        _removeBtn = UiTheme.CreateSecondaryButton("Xóa mục", width: 118, height: 34, tabIndex: 4);
        _clearBtn = UiTheme.CreateSecondaryButton("Xóa hết", width: 118, height: 34, tabIndex: 5);
        foreach (var b in new[] { _addFolderBtn, _removeBtn, _clearBtn }) b.Margin = new Padding(0, 0, 0, 8);

        _addFilesBtn.Click += (_, _) => PickFiles();
        _addFolderBtn.Click += (_, _) => PickFolder();
        _removeBtn.Click += (_, _) => RemoveSelected();
        _clearBtn.Click += (_, _) => ClearAll();

        sidePanel.Controls.AddRange([_addFilesBtn, _addFolderBtn, _removeBtn, _clearBtn]);
        middle.Controls.Add(listHost, 0, 0);
        middle.Controls.Add(sidePanel, 1, 0);
        listCard.Controls.Add(middle);
        body.Controls.Add(listCard, 0, 0);

        // 2. Limit preset card
        var limitCard = UiTheme.CreateBorderedCard(UiTheme.BgCard, UiTheme.BorderSubtle, new Padding(12, 10, 12, 10));
        limitCard.Margin = new Padding(0, 0, 0, 10);
        var limitStack = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, BackColor = UiTheme.BgCard };
        limitStack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        var presetRow = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, BackColor = UiTheme.BgCard, Margin = new Padding(0) };
        for (int i = 0; i < 4; i++) presetRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));

        _preset1Btn = UiTheme.CreatePresetButton("1 MB", 6);
        _preset2Btn = UiTheme.CreatePresetButton("2 MB", 7);
        _preset5Btn = UiTheme.CreatePresetButton("5 MB", 8);
        _presetCustomBtn = UiTheme.CreatePresetButton("Tùy chọn", 9);
        _preset1Btn.Margin = new Padding(0, 0, 8, 0);
        _preset2Btn.Margin = new Padding(0, 0, 8, 0);
        _preset5Btn.Margin = new Padding(0, 0, 8, 0);
        _presetCustomBtn.Margin = new Padding(0);

        _preset1Btn.Click += (_, _) => SelectPreset(PresetKind.Mb1);
        _preset2Btn.Click += (_, _) => SelectPreset(PresetKind.Mb2);
        _preset5Btn.Click += (_, _) => SelectPreset(PresetKind.Mb5);
        _presetCustomBtn.Click += (_, _) => SelectPreset(PresetKind.Custom);

        presetRow.Controls.Add(_preset1Btn, 0, 0);
        presetRow.Controls.Add(_preset2Btn, 1, 0);
        presetRow.Controls.Add(_preset5Btn, 2, 0);
        presetRow.Controls.Add(_presetCustomBtn, 3, 0);
        limitStack.Controls.Add(presetRow);

        var customRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Margin = new Padding(0, 8, 0, 0), BackColor = UiTheme.BgCard, Visible = false };
        _customMbBox = new TextBox { Name = "BatchCustomMbBox", Width = 120, PlaceholderText = "vd: 1,5", TabIndex = 10 };
        _customMbBox.TextChanged += (_, _) => RefreshUi();
        _customValidationLabel = new Label { Text = "MB (1 MB = 1.000.000 byte)", ForeColor = UiTheme.TextMuted, AutoSize = true, Margin = new Padding(8, 5, 0, 0) };
        customRow.Controls.AddRange([_customMbBox, _customValidationLabel]);
        customRow.Tag = "CustomRow";
        limitStack.Controls.Add(customRow);

        limitCard.Controls.Add(limitStack);
        body.Controls.Add(limitCard, 0, 1);

        // 3. Output directory bar
        var outCard = UiTheme.CreateBorderedCard(UiTheme.BgCard, UiTheme.BorderSubtle, new Padding(12, 8, 12, 8));
        outCard.Margin = new Padding(0, 0, 0, 12);
        var outRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, BackColor = UiTheme.BgCard };
        outRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        outRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        outRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        outRow.Controls.Add(new Label { Text = "Thư mục xuất:", AutoSize = true, Anchor = AnchorStyles.Left, Font = new Font("Segoe UI", 9.2f, FontStyle.Bold), Margin = new Padding(0, 5, 8, 0) }, 0, 0);
        _outputDirBox = new TextBox { Name = "BatchOutputDirBox", Dock = DockStyle.Fill, Margin = new Padding(0, 3, 8, 0), TabIndex = 11 };
        _outputDirBox.TextChanged += (_, _) => RefreshUi();
        _browseOutDirBtn = UiTheme.CreateSecondaryButton("Chọn...", width: 82, height: 30, tabIndex: 12);
        _browseOutDirBtn.Click += (_, _) => PickOutputFolder();
        outRow.Controls.Add(_outputDirBox, 1, 0);
        outRow.Controls.Add(_browseOutDirBtn, 2, 0);
        outCard.Controls.Add(outRow);
        body.Controls.Add(outCard, 0, 2);

        // 4. Start + Cancel
        var actionRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 0, 0, 6), BackColor = UiTheme.BgWindow };
        actionRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        actionRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _startBtn = UiTheme.CreatePrimaryButton("Bắt đầu nén hàng loạt", height: 42, tabIndex: 13);
        _startBtn.Name = "BatchStartButton";
        _startBtn.Dock = DockStyle.Fill;
        _startBtn.Enabled = false;
        _startBtn.Click += async (_, _) => await StartBatchAsync();

        _cancelBtn = UiTheme.CreateSecondaryButton("Hủy", width: 92, height: 42, tabIndex: 14);
        _cancelBtn.Visible = false;
        _cancelBtn.Margin = new Padding(10, 0, 0, 0);
        _cancelBtn.Click += (_, _) => _cts?.Cancel();

        actionRow.Controls.Add(_startBtn, 0, 0);
        actionRow.Controls.Add(_cancelBtn, 1, 0);
        body.Controls.Add(actionRow, 0, 3);

        // 5. Progress + status
        var progPanel = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, BackColor = UiTheme.BgWindow };
        progPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        _progressBar = new ProgressBar { Dock = DockStyle.Top, Height = 6, Style = ProgressBarStyle.Continuous, Visible = false, Margin = new Padding(0, 0, 0, 4) };
        _statusLabel = new Label { Text = string.Empty, ForeColor = UiTheme.TextMuted, AutoSize = true, Visible = false, Margin = new Padding(0, 0, 0, 4) };
        progPanel.Controls.Add(_progressBar);
        progPanel.Controls.Add(_statusLabel);
        body.Controls.Add(progPanel, 0, 4);

        // 6. Result banner
        _resultBanner = UiTheme.CreateBorderedCard(UiTheme.SuccessBg, UiTheme.SuccessBorder, new Padding(12));
        _resultBanner.Visible = false;
        var bannerRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, BackColor = Color.Transparent };
        bannerRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        bannerRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _resultLabel = new Label { Name = "BatchResultLabel", ForeColor = UiTheme.SuccessText, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 10, 0) };
        _openOutDirBtn = UiTheme.CreateSecondaryButton("Mở thư mục kết quả", width: 152, height: 34, tabIndex: 15);
        _openOutDirBtn.Click += (_, _) => UiTheme.SafeOpenFolderSelect(this, _lastOutputDir);
        bannerRow.Controls.Add(_resultLabel, 0, 0);
        bannerRow.Controls.Add(_openOutDirBtn, 1, 0);
        _resultBanner.Controls.Add(bannerRow);
        body.Controls.Add(_resultBanner, 0, 5);

        Controls.Add(body);
        Controls.Add(headerBar);

        WireDrop(this);
        WireDrop(_emptyHintPanel);
        WireDrop(_listView);
        FormClosed += (_, _) =>
        {
            _cts?.Cancel();
            _cts?.Dispose();
        };
        RefreshUi();
    }

    public void AddPaths(IEnumerable<string> paths)
    {
        if (_isBusy) return;
        var found = BatchFitService.CollectSupportedFiles(paths);
        int added = 0;
        foreach (string f in found)
        {
            if (_files.Contains(f, StringComparer.OrdinalIgnoreCase)) continue;
            _files.Add(f);
            long len = new FileInfo(f).Length;
            var lvi = new ListViewItem(Path.GetFileName(f));
            lvi.SubItems.Add(UiTheme.FormatMb(len));
            lvi.SubItems.Add("—");
            lvi.SubItems.Add("Chờ xử lý");
            _listView.Items.Add(lvi);
            added++;
        }

        if (added > 0 && string.IsNullOrWhiteSpace(_outputDirBox.Text))
        {
            string baseDir = Path.GetDirectoryName(_files[0]) ?? Environment.CurrentDirectory;
            _outputDirBox.Text = Path.Combine(baseDir, "SizeFit_Output");
        }
        RefreshUi();
    }

    private void WireDrop(Control ctrl)
    {
        ctrl.AllowDrop = true;
        ctrl.DragEnter += (_, e) =>
        {
            e.Effect = (!_isBusy && e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
                ? DragDropEffects.Copy
                : DragDropEffects.None;
        };
        ctrl.DragDrop += (_, e) =>
        {
            if (!_isBusy && e.Data?.GetData(DataFormats.FileDrop) is string[] dropped)
                AddPaths(dropped);
        };
    }

    private void PickFiles()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Chọn nhiều file PDF, JPG hoặc PNG",
            Filter = "PDF và ảnh (*.pdf;*.jpg;*.jpeg;*.png)|*.pdf;*.jpg;*.jpeg;*.png|Tất cả file (*.*)|*.*",
            Multiselect = true
        };
        if (dlg.ShowDialog(this) == DialogResult.OK) AddPaths(dlg.FileNames);
    }

    private void PickFolder()
    {
        using var fbd = new FolderBrowserDialog { Description = "Chọn thư mục chứa ảnh/PDF cần nén" };
        if (fbd.ShowDialog(this) == DialogResult.OK && Directory.Exists(fbd.SelectedPath))
            AddPaths([fbd.SelectedPath]);
    }

    private void PickOutputFolder()
    {
        using var fbd = new FolderBrowserDialog
        {
            Description = "Chọn thư mục lưu các file sau nén",
            SelectedPath = _outputDirBox.Text,
            ShowNewFolderButton = true
        };
        if (fbd.ShowDialog(this) == DialogResult.OK) _outputDirBox.Text = fbd.SelectedPath;
    }

    private void RemoveSelected()
    {
        if (_listView.SelectedIndices.Count == 0) return;
        int idx = _listView.SelectedIndices[0];
        _files.RemoveAt(idx);
        _listView.Items.RemoveAt(idx);
        RefreshUi();
    }

    private void ClearAll()
    {
        _files.Clear();
        _listView.Items.Clear();
        _resultBanner.Visible = false;
        RefreshUi();
    }

    private void SelectPreset(PresetKind p)
    {
        if (_isBusy) return;
        _selectedPreset = p;
        var customRow = _customMbBox.Parent!;
        customRow.Visible = (p == PresetKind.Custom);
        if (p == PresetKind.Custom) _customMbBox.Focus();
        RefreshUi();
    }

    private bool TryGetLimit(out long limitBytes, out string label)
    {
        switch (_selectedPreset)
        {
            case PresetKind.Mb1: limitBytes = 1_000_000L; label = "1 MB"; return true;
            case PresetKind.Mb2: limitBytes = 2_000_000L; label = "2 MB"; return true;
            case PresetKind.Mb5: limitBytes = 5_000_000L; label = "5 MB"; return true;
            case PresetKind.Custom:
                string raw = _customMbBox.Text.Trim().Replace(',', '.');
                if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double mb) &&
                    !double.IsNaN(mb) && !double.IsInfinity(mb) && mb > 0)
                {
                    limitBytes = (long)Math.Floor(mb * BytesPerDecimalMb);
                    if (limitBytes > 0)
                    {
                        label = mb.ToString("0.###", CultureInfo.GetCultureInfo("vi-VN")) + " MB";
                        return true;
                    }
                }
                limitBytes = 0; label = string.Empty; return false;
            default:
                limitBytes = 0; label = string.Empty; return false;
        }
    }

    private async Task StartBatchAsync() => await RunBatchAsync();

    internal async Task<BatchSummary?> RunBatchAsync()
    {
        if (_isBusy || _files.Count == 0) return null;
        if (!TryGetLimit(out long limitBytes, out string limitLabel)) return null;
        string outDir = _outputDirBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(outDir)) return null;

        var snapshot = _files.ToList();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        CancellationToken ct = _cts.Token;

        SetBusy(true);
        _resultBanner.Visible = false;
        _progressBar.Visible = true;
        _progressBar.Maximum = snapshot.Count;
        _progressBar.Value = 0;
        _statusLabel.Visible = true;
        _statusLabel.Text = $"Đang nén 0/{snapshot.Count} file dưới {limitLabel}...";

        var itemStatus = new Progress<(int Index, string Message)>(u =>
        {
            if (IsDisposed || u.Index >= _listView.Items.Count) return;
            _listView.Items[u.Index].SubItems[3].Text = u.Message;
        });

        var itemDone = new Progress<BatchItemProgress>(u =>
        {
            if (IsDisposed || u.Index >= _listView.Items.Count) return;
            var item = _listView.Items[u.Index];
            item.SubItems[2].Text = u.Result.ResultBytes is long b ? UiTheme.FormatMb(b) : "—";
            item.SubItems[3].Text = u.Result.Status switch
            {
                FitStatus.Success => "Đạt",
                FitStatus.AlreadyUnderLimit => "Gốc đã đạt",
                FitStatus.NotReached => "Chưa đạt",
                FitStatus.Cancelled => "Đã hủy",
                _ => "Lỗi: " + u.Result.Reason
            };
            _progressBar.Value = Math.Min(_progressBar.Maximum, u.Index + 1);
            _statusLabel.Text = $"Đang xử lý {u.Index + 1}/{u.Total}...";
        });

        try
        {
            BatchSummary summary = await Task.Run(
                () => _service.RunBatch(snapshot, limitBytes, outDir, itemDone, itemStatus, ct), ct);
            if (!IsDisposed)
            {
                _lastOutputDir = summary.OutputDirectory;
                _resultLabel.Text =
                    $"Hoàn tất: {summary.Succeeded} đạt · {summary.AlreadyUnderLimit} gốc đã đạt · {summary.NotReached} chưa đạt · {summary.Failed} lỗi";
                _resultBanner.Visible = true;
            }
            return summary;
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
        RefreshUi();
    }

    private void RefreshUi()
    {
        UiTheme.StylePresetButton(_preset1Btn, _selectedPreset == PresetKind.Mb1);
        UiTheme.StylePresetButton(_preset2Btn, _selectedPreset == PresetKind.Mb2);
        UiTheme.StylePresetButton(_preset5Btn, _selectedPreset == PresetKind.Mb5);
        UiTheme.StylePresetButton(_presetCustomBtn, _selectedPreset == PresetKind.Custom);

        bool hasFiles = _files.Count > 0;
        _emptyHintPanel.Visible = !hasFiles;
        bool hasLimit = TryGetLimit(out _, out string label);
        bool hasOutDir = !string.IsNullOrWhiteSpace(_outputDirBox.Text);

        _addFilesBtn.Enabled = !_isBusy;
        _addFolderBtn.Enabled = !_isBusy;
        _removeBtn.Enabled = !_isBusy && _listView.SelectedIndices.Count > 0;
        _clearBtn.Enabled = !_isBusy && hasFiles;
        _preset1Btn.Enabled = !_isBusy;
        _preset2Btn.Enabled = !_isBusy;
        _preset5Btn.Enabled = !_isBusy;
        _presetCustomBtn.Enabled = !_isBusy;
        _customMbBox.Enabled = !_isBusy;
        _outputDirBox.Enabled = !_isBusy;
        _browseOutDirBtn.Enabled = !_isBusy;

        _startBtn.Enabled = !_isBusy && hasFiles && hasLimit && hasOutDir;
        _startBtn.Text = hasFiles && hasLimit ? $"Bắt đầu nén {_files.Count} file (< {label})" : "Bắt đầu nén hàng loạt";
        _startBtn.BackColor = _startBtn.Enabled ? UiTheme.BrandBlue : Color.FromArgb(164, 178, 198);
    }
}
