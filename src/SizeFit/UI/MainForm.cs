using System.Drawing.Drawing2D;
using System.Globalization;
using SizeFit.Core;

namespace SizeFit.UI;

public sealed class MainForm : Form
{
    private const long BytesPerDecimalMb = 1_000_000L;

    // Palette matching Sol's mockup
    private static readonly Color BgWindow = Color.FromArgb(245, 247, 250);       // #F5F7FA
    private static readonly Color BgCard = Color.White;
    private static readonly Color BorderSubtle = Color.FromArgb(216, 224, 232);   // #D8E0E8
    private static readonly Color TextPrimary = Color.FromArgb(22, 35, 52);       // #162334
    private static readonly Color TextMuted = Color.FromArgb(92, 107, 125);
    private static readonly Color BrandBlue = Color.FromArgb(23, 78, 166);        // #174EA6
    private static readonly Color BrandBlueTint = Color.FromArgb(232, 240, 254);

    private static readonly Color SuccessBg = Color.FromArgb(234, 247, 238);
    private static readonly Color SuccessBorder = Color.FromArgb(167, 223, 183);
    private static readonly Color SuccessText = Color.FromArgb(19, 94, 43);
    private static readonly Color SuccessIcon = Color.FromArgb(24, 128, 56);

    private static readonly Color WarnBg = Color.FromArgb(254, 247, 230);
    private static readonly Color WarnBorder = Color.FromArgb(242, 210, 139);
    private static readonly Color WarnText = Color.FromArgb(138, 83, 0);

    private static readonly Color ErrorBg = Color.FromArgb(252, 236, 236);
    private static readonly Color ErrorBorder = Color.FromArgb(243, 183, 183);
    private static readonly Color ErrorText = Color.FromArgb(158, 28, 28);

    private readonly FitService _fitService = new();
    private CancellationTokenSource? _runCts;
    private bool _isRunning;

    private string? _selectedFilePath;
    private long? _selectedFileBytes;
    private PresetKind? _selectedPreset;
    private FitResult? _lastResult;

    private enum PresetKind
    {
        Mb1,
        Mb2,
        Mb5,
        Custom
    }

    // Controls
    private readonly TableLayoutPanel _rootLayout;
    private readonly Label _headingLabel;

    // Drop / Selected file area
    private readonly Panel _fileCard;
    private readonly TableLayoutPanel _emptyDropPanel;
    private readonly Label _emptyDropLabel;
    private readonly Button _browseButton;

    private readonly TableLayoutPanel _selectedFilePanel;
    private readonly PictureBox _fileBadgeBox;
    private readonly Label _fileNameLabel;
    private readonly Label _fileSizeLabel;
    private readonly Button _changeFileButton;

    // Limit presets
    private readonly Label _limitHeaderLabel;
    private readonly TableLayoutPanel _presetGrid;
    private readonly Button _preset1Btn;
    private readonly Button _preset2Btn;
    private readonly Button _preset5Btn;
    private readonly Button _presetCustomBtn;

    private readonly Panel _customInputRow;
    private readonly TextBox _customMbTextBox;
    private readonly Label _customUnitLabel;
    private readonly Label _customValidationLabel;

    // Primary action row
    private readonly TableLayoutPanel _actionRow;
    private readonly Button _compressButton;
    private readonly Button _cancelButton;
    private readonly Label _progressLabel;

    // Result card
    private readonly Panel _resultCard;
    private readonly TableLayoutPanel _resultLayout;
    private readonly PictureBox _resultIconBox;
    private readonly Label _resultTitleLabel;
    private readonly Label _resultSizeLabel;
    private readonly Label _resultDetailLabel;
    private readonly FlowLayoutPanel _resultActionsFlow;
    private readonly Button _openFileButton;
    private readonly Button _openFolderButton;
    private readonly Button _saveSmallestButton;
    private readonly Button _rasterFallbackButton;

    // Footer extra tools
    private readonly TableLayoutPanel _toolsFooterRow;
    private readonly Button _mergeImagesButton;
    private readonly Button _reorderPdfButton;
    private readonly Button _batchCompressButton;

    public MainForm(string? initialFilePath = null)
    {
        Text = "SizeFit";
        BackColor = BgWindow;
        ForeColor = TextPrimary;
        Font = new Font("Segoe UI", 10f, FontStyle.Regular);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        MinimumSize = new Size(540, 360);
        KeyPreview = true;
        AllowDrop = true;

        _rootLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Padding = new Padding(24, 22, 24, 24),
            BackColor = BgWindow,
            MinimumSize = new Size(536, 0)
        };
        _rootLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        // 1. Heading
        _headingLabel = new Label
        {
            Text = "Nén PDF và ảnh",
            Font = new Font("Segoe UI", 20f, FontStyle.Bold),
            ForeColor = TextPrimary,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 16)
        };
        _rootLayout.Controls.Add(_headingLabel);

        // 2. File drop / selected file card
        _fileCard = CreateRoundedBorderPanel(BgCard, BorderSubtle, new Padding(14));
        _fileCard.AllowDrop = true;
        _fileCard.Margin = new Padding(0, 0, 0, 18);

        // 2a. Empty drop state
        _emptyDropPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            BackColor = Color.Transparent,
            Padding = new Padding(8, 10, 8, 10)
        };
        _emptyDropPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        _emptyDropLabel = new Label
        {
            Name = "EmptyDropLabel",
            Text = "Thả một file PDF, JPG hoặc PNG vào đây",
            Font = new Font("Segoe UI", 10.5f, FontStyle.Regular),
            ForeColor = TextMuted,
            TextAlign = ContentAlignment.MiddleCenter,
            AutoSize = true,
            Anchor = AnchorStyles.None,
            Margin = new Padding(0, 0, 0, 10)
        };

        _browseButton = CreateSecondaryButton("Chọn file", width: 120);
        _browseButton.Name = "BrowseButton";
        _browseButton.Anchor = AnchorStyles.None;
        _browseButton.TabIndex = 1;
        _browseButton.AccessibleName = "Chọn file PDF, JPG hoặc PNG";
        _browseButton.Click += (_, _) => PickFileViaDialog();

        _emptyDropPanel.Controls.Add(_emptyDropLabel);
        _emptyDropPanel.Controls.Add(_browseButton);

        // 2b. Selected file state
        _selectedFilePanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 3,
            BackColor = Color.Transparent,
            Visible = false
        };
        _selectedFilePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 52f));
        _selectedFilePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        _selectedFilePanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _fileBadgeBox = new PictureBox
        {
            Size = new Size(42, 46),
            Margin = new Padding(0, 0, 10, 0),
            Anchor = AnchorStyles.Left,
            BackColor = Color.Transparent
        };
        _fileBadgeBox.Paint += PaintFileBadge;

        var fileMetaPanel = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 2, 10, 0),
            BackColor = Color.Transparent
        };
        fileMetaPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        _fileNameLabel = new Label
        {
            Name = "FileNameLabel",
            Text = string.Empty,
            Font = new Font("Segoe UI", 11f, FontStyle.Bold),
            ForeColor = TextPrimary,
            AutoSize = true,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = new Padding(0)
        };
        _fileSizeLabel = new Label
        {
            Name = "FileSizeLabel",
            Text = string.Empty,
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular),
            ForeColor = TextMuted,
            AutoSize = true,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = new Padding(0, 2, 0, 0)
        };
        fileMetaPanel.Controls.Add(_fileNameLabel);
        fileMetaPanel.Controls.Add(_fileSizeLabel);

        _changeFileButton = CreateSecondaryButton("Đổi file", width: 92);
        _changeFileButton.Name = "ChangeFileButton";
        _changeFileButton.Anchor = AnchorStyles.Right;
        _changeFileButton.TabIndex = 2;
        _changeFileButton.AccessibleName = "Đổi file khác";
        _changeFileButton.Click += (_, _) => PickFileViaDialog();

        _selectedFilePanel.Controls.Add(_fileBadgeBox, 0, 0);
        _selectedFilePanel.Controls.Add(fileMetaPanel, 1, 0);
        _selectedFilePanel.Controls.Add(_changeFileButton, 2, 0);

        _fileCard.Controls.Add(_emptyDropPanel);
        _fileCard.Controls.Add(_selectedFilePanel);
        _rootLayout.Controls.Add(_fileCard);

        // 3. Limit header + presets
        _limitHeaderLabel = new Label
        {
            Text = "Giới hạn tải lên",
            Font = new Font("Segoe UI", 10.5f, FontStyle.Bold),
            ForeColor = TextPrimary,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 8)
        };
        _rootLayout.Controls.Add(_limitHeaderLabel);

        _presetGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 4,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, 10),
            BackColor = BgWindow
        };
        for (int i = 0; i < 4; i++)
        {
            _presetGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
        }

        _preset1Btn = CreatePresetButton("1 MB", tabIndex: 3);
        _preset1Btn.Name = "Preset1Btn";
        _preset2Btn = CreatePresetButton("2 MB", tabIndex: 4);
        _preset2Btn.Name = "Preset2Btn";
        _preset5Btn = CreatePresetButton("5 MB", tabIndex: 5);
        _preset5Btn.Name = "Preset5Btn";
        _presetCustomBtn = CreatePresetButton("Tùy chọn", tabIndex: 6);
        _presetCustomBtn.Name = "PresetCustomBtn";

        _preset1Btn.Margin = new Padding(0, 0, 8, 0);
        _preset2Btn.Margin = new Padding(0, 0, 8, 0);
        _preset5Btn.Margin = new Padding(0, 0, 8, 0);
        _presetCustomBtn.Margin = new Padding(0);

        _preset1Btn.Click += (_, _) => SelectPreset(PresetKind.Mb1);
        _preset2Btn.Click += (_, _) => SelectPreset(PresetKind.Mb2);
        _preset5Btn.Click += (_, _) => SelectPreset(PresetKind.Mb5);
        _presetCustomBtn.Click += (_, _) => SelectPreset(PresetKind.Custom);

        _presetGrid.Controls.Add(_preset1Btn, 0, 0);
        _presetGrid.Controls.Add(_preset2Btn, 1, 0);
        _presetGrid.Controls.Add(_preset5Btn, 2, 0);
        _presetGrid.Controls.Add(_presetCustomBtn, 3, 0);
        _rootLayout.Controls.Add(_presetGrid);

        // 3b. Custom input row (hidden until "Tùy chọn" selected)
        _customInputRow = new Panel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Visible = false,
            Margin = new Padding(0, 0, 0, 10),
            BackColor = BgWindow
        };

        var customFlow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 3,
            BackColor = BgWindow
        };
        customFlow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140f));
        customFlow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42f));
        customFlow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        _customMbTextBox = new TextBox
        {
            Name = "CustomMbTextBox",
            Font = new Font("Segoe UI", 10.5f),
            PlaceholderText = "Ví dụ: 1,5",
            TabIndex = 7,
            AccessibleName = "Nhập giới hạn dung lượng theo MB",
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 6, 0)
        };
        _customMbTextBox.TextChanged += (_, _) => RefreshUiState();

        _customUnitLabel = new Label
        {
            Text = "MB",
            Font = new Font("Segoe UI", 10f, FontStyle.Bold),
            ForeColor = TextPrimary,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0)
        };

        _customValidationLabel = new Label
        {
            Name = "CustomValidationLabel",
            Text = "1 MB = 1.000.000 byte",
            Font = new Font("Segoe UI", 9f),
            ForeColor = TextMuted,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(6, 0, 0, 0)
        };

        customFlow.Controls.Add(_customMbTextBox, 0, 0);
        customFlow.Controls.Add(_customUnitLabel, 1, 0);
        customFlow.Controls.Add(_customValidationLabel, 2, 0);
        _customInputRow.Controls.Add(customFlow);
        _rootLayout.Controls.Add(_customInputRow);

        // 4. Primary CTA row
        _actionRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            Margin = new Padding(0, 4, 0, 6),
            BackColor = BgWindow
        };
        _actionRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        _actionRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _compressButton = new Button
        {
            Name = "CompressButton",
            Text = "Chọn file và mức giới hạn",
            Height = 46,
            Dock = DockStyle.Fill,
            FlatStyle = FlatStyle.Flat,
            BackColor = BrandBlue,
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 11f, FontStyle.Bold),
            Cursor = Cursors.Hand,
            TabIndex = 8,
            Enabled = false,
            AccessibleName = "Bắt đầu nén file"
        };
        _compressButton.FlatAppearance.BorderSize = 0;
        _compressButton.Click += async (_, _) => await StartCompressionAsync();

        _cancelButton = CreateSecondaryButton("Hủy", width: 88);
        _cancelButton.Name = "CancelButton";
        _cancelButton.Height = 46;
        _cancelButton.Visible = false;
        _cancelButton.Margin = new Padding(10, 0, 0, 0);
        _cancelButton.TabIndex = 9;
        _cancelButton.AccessibleName = "Hủy quá trình nén";
        _cancelButton.Click += (_, _) => CancelRunningCompression();

        _actionRow.Controls.Add(_compressButton, 0, 0);
        _actionRow.Controls.Add(_cancelButton, 1, 0);
        _rootLayout.Controls.Add(_actionRow);

        _progressLabel = new Label
        {
            Text = string.Empty,
            Font = new Font("Segoe UI", 9f),
            ForeColor = TextMuted,
            AutoSize = true,
            Visible = false,
            Margin = new Padding(0, 0, 0, 10)
        };
        _rootLayout.Controls.Add(_progressLabel);

        // 5. Result card
        _resultCard = CreateRoundedBorderPanel(SuccessBg, SuccessBorder, new Padding(16));
        _resultCard.Visible = false;
        _resultCard.Margin = new Padding(0, 8, 0, 0);

        _resultLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            BackColor = Color.Transparent
        };
        _resultLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 36f));
        _resultLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        _resultIconBox = new PictureBox
        {
            Size = new Size(26, 26),
            Margin = new Padding(0, 2, 10, 0),
            BackColor = Color.Transparent
        };
        _resultIconBox.Paint += PaintResultIcon;

        var resultContent = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            BackColor = Color.Transparent,
            Margin = new Padding(0)
        };
        resultContent.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        _resultTitleLabel = new Label
        {
            Name = "ResultTitleLabel",
            Text = string.Empty,
            Font = new Font("Segoe UI", 11f, FontStyle.Bold),
            AutoSize = true,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = new Padding(0)
        };

        _resultSizeLabel = new Label
        {
            Name = "ResultSizeLabel",
            Text = string.Empty,
            Font = new Font("Segoe UI", 18f, FontStyle.Bold),
            ForeColor = TextPrimary,
            AutoSize = true,
            Margin = new Padding(0, 4, 0, 2)
        };

        _resultDetailLabel = new Label
        {
            Name = "ResultDetailLabel",
            Text = string.Empty,
            Font = new Font("Segoe UI", 9.5f),
            ForeColor = TextMuted,
            AutoSize = true,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = new Padding(0, 0, 0, 12)
        };

        _resultActionsFlow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0),
            BackColor = Color.Transparent
        };

        _openFileButton = CreateSecondaryButton("Mở file", width: 118);
        _openFileButton.Name = "OpenFileButton";
        _openFileButton.TabIndex = 10;
        _openFileButton.Margin = new Padding(0, 0, 10, 0);
        _openFileButton.Click += (_, _) => OpenResultFile();

        _openFolderButton = CreateSecondaryButton("Mở thư mục", width: 132);
        _openFolderButton.Name = "OpenFolderButton";
        _openFolderButton.TabIndex = 11;
        _openFolderButton.Margin = new Padding(0, 0, 10, 0);
        _openFolderButton.Click += (_, _) => OpenResultFolder();

        _saveSmallestButton = new Button
        {
            Name = "SaveSmallestButton",
            Text = "Lưu bản này",
            Height = 36,
            AutoSize = true,
            MinimumSize = new Size(140, 36),
            Padding = new Padding(12, 0, 12, 0),
            FlatStyle = FlatStyle.Flat,
            BackColor = BrandBlue,
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
            Cursor = Cursors.Hand,
            TabIndex = 12,
            Visible = false,
            Margin = new Padding(0)
        };
        _saveSmallestButton.FlatAppearance.BorderSize = 0;
        _saveSmallestButton.Click += (_, _) => CommitSmallestOutput();

        _rasterFallbackButton = CreateSecondaryButton("Nén mạnh (chuyển trang thành ảnh)", width: 230);
        _rasterFallbackButton.Name = "RasterFallbackButton";
        _rasterFallbackButton.AutoSize = true;
        _rasterFallbackButton.MinimumSize = new Size(210, 36);
        _rasterFallbackButton.Padding = new Padding(10, 0, 10, 0);
        _rasterFallbackButton.TabIndex = 13;
        _rasterFallbackButton.Visible = false;
        _rasterFallbackButton.Margin = new Padding(8, 0, 0, 0);
        _rasterFallbackButton.Click += async (_, _) => await StartRasterFallbackAsync();

        _resultActionsFlow.Controls.Add(_openFileButton);
        _resultActionsFlow.Controls.Add(_openFolderButton);
        _resultActionsFlow.Controls.Add(_saveSmallestButton);
        _resultActionsFlow.Controls.Add(_rasterFallbackButton);

        resultContent.Controls.Add(_resultTitleLabel);
        resultContent.Controls.Add(_resultSizeLabel);
        resultContent.Controls.Add(_resultDetailLabel);
        resultContent.Controls.Add(_resultActionsFlow);

        _resultLayout.Controls.Add(_resultIconBox, 0, 0);
        _resultLayout.Controls.Add(resultContent, 1, 0);
        _resultCard.Controls.Add(_resultLayout);
        _rootLayout.Controls.Add(_resultCard);

        // 6. Footer tools row (Image->PDF, PDF Page Reorder/Split & Batch Compress)
        _toolsFooterRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 3,
            Margin = new Padding(0, 16, 0, 0),
            BackColor = BgWindow
        };
        _toolsFooterRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34f));
        _toolsFooterRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36f));
        _toolsFooterRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30f));

        _mergeImagesButton = CreateSecondaryButton("Ghép ảnh → PDF", width: 140);
        _mergeImagesButton.Name = "MergeImagesButton";
        _mergeImagesButton.Dock = DockStyle.Fill;
        _mergeImagesButton.Height = 38;
        _mergeImagesButton.Margin = new Padding(0, 0, 6, 0);
        _mergeImagesButton.TabIndex = 14;
        _mergeImagesButton.Click += (_, _) => OpenMergeImagesDialog();

        _reorderPdfButton = CreateSecondaryButton("Trang PDF & Tách", width: 148);
        _reorderPdfButton.Name = "ReorderPdfButton";
        _reorderPdfButton.UseMnemonic = false;
        _reorderPdfButton.Dock = DockStyle.Fill;
        _reorderPdfButton.Height = 38;
        _reorderPdfButton.Margin = new Padding(3, 0, 3, 0);
        _reorderPdfButton.TabIndex = 15;
        _reorderPdfButton.Click += (_, _) => OpenReorderPdfDialog();

        _batchCompressButton = CreateSecondaryButton("Nén nhiều file", width: 130);
        _batchCompressButton.Name = "BatchCompressButton";
        _batchCompressButton.Dock = DockStyle.Fill;
        _batchCompressButton.Height = 38;
        _batchCompressButton.Margin = new Padding(6, 0, 0, 0);
        _batchCompressButton.TabIndex = 16;
        _batchCompressButton.Click += (_, _) => OpenBatchCompressDialog();

        _toolsFooterRow.Controls.Add(_mergeImagesButton, 0, 0);
        _toolsFooterRow.Controls.Add(_reorderPdfButton, 1, 0);
        _toolsFooterRow.Controls.Add(_batchCompressButton, 2, 0);
        _rootLayout.Controls.Add(_toolsFooterRow);

        Controls.Add(_rootLayout);

        // Wire drag-and-drop across form and card
        WireDragDrop(this);
        WireDragDrop(_fileCard);
        WireDragDrop(_emptyDropPanel);
        WireDragDrop(_selectedFilePanel);

        KeyDown += HandleKeyDown;
        FormClosed += (_, _) => _fitService.Dispose();

        if (!string.IsNullOrWhiteSpace(initialFilePath) && File.Exists(initialFilePath))
        {
            SetSelectedFile(initialFilePath);
        }
        else
        {
            RefreshUiState();
        }
    }

    private void WireDragDrop(Control ctrl)
    {
        ctrl.AllowDrop = true;
        ctrl.DragEnter += (_, e) =>
        {
            if (_isRunning)
            {
                e.Effect = DragDropEffects.None;
                return;
            }
            if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
            {
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                e.Effect = files is { Length: > 0 } ? DragDropEffects.Copy : DragDropEffects.None;
            }
        };
        ctrl.DragDrop += (_, e) =>
        {
            if (_isRunning) return;
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            {
                SetSelectedFile(files[0]);
            }
        };
    }

    private void HandleKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Control && e.KeyCode == Keys.O && !_isRunning)
        {
            PickFileViaDialog();
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Escape && _isRunning)
        {
            CancelRunningCompression();
            e.Handled = true;
        }
    }

    private void PickFileViaDialog()
    {
        if (_isRunning) return;
        using var dlg = new OpenFileDialog
        {
            Title = "Chọn file PDF, ảnh JPEG hoặc PNG",
            Filter = "PDF và ảnh (*.pdf;*.jpg;*.jpeg;*.png)|*.pdf;*.jpg;*.jpeg;*.png|File PDF (*.pdf)|*.pdf|Ảnh JPEG/PNG (*.jpg;*.jpeg;*.png)|*.jpg;*.jpeg;*.png|Tất cả file (*.*)|*.*",
            Multiselect = false
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            SetSelectedFile(dlg.FileName);
        }
    }

    private void SetSelectedFile(string path)
    {
        _fitService.DiscardPendingTemp();
        _lastResult = null;
        _resultCard.Visible = false;

        _selectedFilePath = path;
        try
        {
            _selectedFileBytes = File.Exists(path) ? new FileInfo(path).Length : null;
        }
        catch
        {
            _selectedFileBytes = null;
        }

        _fileNameLabel.Text = Path.GetFileName(path);
        _fileSizeLabel.Text = _selectedFileBytes is long b ? FormatMbWithBytesHint(b, null) : "Không đọc được dung lượng";

        _emptyDropPanel.Visible = false;
        _selectedFilePanel.Visible = true;
        _fileBadgeBox.Invalidate();
        RefreshUiState();
    }

    private void SelectPreset(PresetKind preset)
    {
        if (_isRunning) return;
        _selectedPreset = preset;
        _customInputRow.Visible = (preset == PresetKind.Custom);
        if (preset == PresetKind.Custom)
        {
            _customMbTextBox.Focus();
        }
        RefreshUiState();
    }

    private bool TryGetLimit(out long limitBytes, out string displayLimit, out string? validationError)
    {
        validationError = null;
        switch (_selectedPreset)
        {
            case PresetKind.Mb1:
                limitBytes = 1L * BytesPerDecimalMb;
                displayLimit = "1 MB";
                return true;
            case PresetKind.Mb2:
                limitBytes = 2L * BytesPerDecimalMb;
                displayLimit = "2 MB";
                return true;
            case PresetKind.Mb5:
                limitBytes = 5L * BytesPerDecimalMb;
                displayLimit = "5 MB";
                return true;
            case PresetKind.Custom:
                string raw = _customMbTextBox.Text.Trim();
                if (string.IsNullOrEmpty(raw))
                {
                    limitBytes = 0;
                    displayLimit = string.Empty;
                    validationError = "Nhập số MB muốn giới hạn (ví dụ: 1,5).";
                    return false;
                }
                string normalized = raw.Replace(',', '.');
                if (!double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out double mb) ||
                    double.IsNaN(mb) || double.IsInfinity(mb) || mb <= 0)
                {
                    limitBytes = 0;
                    displayLimit = string.Empty;
                    validationError = "Mức dung lượng phải là số lớn hơn 0.";
                    return false;
                }
                limitBytes = (long)Math.Floor(mb * BytesPerDecimalMb);
                if (limitBytes <= 0)
                {
                    validationError = "Mức quy đổi phải tối thiểu 1 byte.";
                    displayLimit = string.Empty;
                    return false;
                }
                displayLimit = FormatMbLabel(mb) + " MB";
                return true;
            default:
                limitBytes = 0;
                displayLimit = string.Empty;
                return false;
        }
    }

    private void RefreshUiState()
    {
        StylePresetButton(_preset1Btn, _selectedPreset == PresetKind.Mb1);
        StylePresetButton(_preset2Btn, _selectedPreset == PresetKind.Mb2);
        StylePresetButton(_preset5Btn, _selectedPreset == PresetKind.Mb5);
        StylePresetButton(_presetCustomBtn, _selectedPreset == PresetKind.Custom);

        bool hasFile = !string.IsNullOrWhiteSpace(_selectedFilePath);
        bool hasLimit = TryGetLimit(out _, out string displayLimit, out string? customErr);

        if (_selectedPreset == PresetKind.Custom)
        {
            if (customErr is not null)
            {
                _customValidationLabel.Text = customErr;
                _customValidationLabel.ForeColor = string.IsNullOrWhiteSpace(_customMbTextBox.Text) ? TextMuted : ErrorText;
            }
            else
            {
                _customValidationLabel.Text = "1 MB = 1.000.000 byte";
                _customValidationLabel.ForeColor = TextMuted;
            }
        }

        if (_isRunning)
        {
            _compressButton.Text = "Đang nén…";
            _compressButton.Enabled = false;
            _compressButton.BackColor = Color.FromArgb(132, 160, 206);
        }
        else if (hasFile && hasLimit)
        {
            _compressButton.Text = $"Nén xuống dưới {displayLimit}";
            _compressButton.Enabled = true;
            _compressButton.BackColor = BrandBlue;
        }
        else if (!hasFile)
        {
            _compressButton.Text = hasLimit ? $"Chọn file để nén dưới {displayLimit}" : "Chọn file và mức giới hạn";
            _compressButton.Enabled = false;
            _compressButton.BackColor = Color.FromArgb(164, 178, 198);
        }
        else
        {
            _compressButton.Text = "Chọn giới hạn tải lên";
            _compressButton.Enabled = false;
            _compressButton.BackColor = Color.FromArgb(164, 178, 198);
        }
    }

    private void SetRunningState(bool running)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => SetRunningState(running));
            return;
        }
        _isRunning = running;
        _browseButton.Enabled = !running;
        _changeFileButton.Enabled = !running;
        _preset1Btn.Enabled = !running;
        _preset2Btn.Enabled = !running;
        _preset5Btn.Enabled = !running;
        _presetCustomBtn.Enabled = !running;
        _customMbTextBox.Enabled = !running;
        _mergeImagesButton.Enabled = !running;
        _reorderPdfButton.Enabled = !running;
        _batchCompressButton.Enabled = !running;
        _cancelButton.Visible = running;
        _progressLabel.Visible = running;
        if (!running)
        {
            _progressLabel.Text = string.Empty;
        }
        RefreshUiState();
    }

    private Task StartCompressionAsync() => RunCompressionAsync(rasterFallbackOnly: false);

    private async Task StartRasterFallbackAsync()
    {
        if (_isRunning || string.IsNullOrWhiteSpace(_selectedFilePath)) return;
        await RunCompressionAsync(rasterFallbackOnly: true);
    }

    private async Task RunCompressionAsync(bool rasterFallbackOnly)
    {
        if (_isRunning || string.IsNullOrWhiteSpace(_selectedFilePath)) return;
        if (!TryGetLimit(out long limitBytes, out string displayLimit, out _)) return;

        string inputPath = _selectedFilePath;
        _resultCard.Visible = false;
        _runCts?.Dispose();
        _runCts = new CancellationTokenSource();
        CancellationToken ct = _runCts.Token;

        SetRunningState(true);
        _progressLabel.Text = rasterFallbackOnly ? "Đang chuẩn bị chuyển trang thành ảnh..." : "Đang chuẩn bị...";

        var progress = new Progress<FitProgress>(p =>
        {
            if (!IsDisposed)
            {
                _progressLabel.Text = p.Message;
            }
        });

        try
        {
            FitResult result = await Task.Run(
                () => _fitService.Run(inputPath, limitBytes, progress, ct, rasterFallbackOnly), ct);
            if (IsDisposed) return;
            ShowResult(result, displayLimit);
        }
        catch (OperationCanceledException)
        {
            if (IsDisposed) return;
            ShowResult(new FitResult(
                FitStatus.Cancelled,
                FitService.DetectKind(inputPath),
                inputPath,
                _selectedFileBytes ?? 0,
                limitBytes,
                null,
                null,
                null,
                "Đã hủy thao tác nén. File và mức đã chọn vẫn được giữ nguyên."
            ), displayLimit);
        }
        finally
        {
            if (!IsDisposed) SetRunningState(false);
        }
    }

    private void CancelRunningCompression()
    {
        if (_isRunning && _runCts is not null && !_runCts.IsCancellationRequested)
        {
            _progressLabel.Text = "Đang hủy và dọn file tạm...";
            _cancelButton.Enabled = false;
            _runCts.Cancel();
            _cancelButton.Enabled = true;
        }
    }

    private void ShowResult(FitResult result, string displayLimit)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => ShowResult(result, displayLimit));
            return;
        }
        _lastResult = result;
        SuspendLayout();
        _resultCard.Visible = true;
        _openFileButton.Visible = false;
        _openFolderButton.Visible = false;
        _saveSmallestButton.Visible = false;
        _rasterFallbackButton.Visible = false;
        _resultSizeLabel.Visible = true;

        switch (result.Status)
        {
            case FitStatus.Success:
                ApplyResultCardTheme(SuccessBg, SuccessBorder);
                _resultTitleLabel.ForeColor = SuccessText;
                _resultTitleLabel.Text = $"Đạt · Dưới {displayLimit}";
                _resultSizeLabel.Text = FormatMbWithBoundaryBytes(result.ResultBytes!.Value, result.LimitBytes);
                string rasterTag = result.IsRasterized ? " · đã chuyển trang thành ảnh" : string.Empty;
                string pngTag = result.ConvertedPngToJpeg ? " · PNG → JPEG" : string.Empty;
                _resultDetailLabel.Text = $"{Path.GetFileName(result.UsableOutputPath)}  (gốc {FormatMbWithBytesHint(result.OriginalBytes, result.LimitBytes)}{rasterTag}{pngTag})";
                _openFileButton.Visible = true;
                _openFolderButton.Visible = true;
                break;

            case FitStatus.AlreadyUnderLimit:
                ApplyResultCardTheme(SuccessBg, SuccessBorder);
                _resultTitleLabel.ForeColor = SuccessText;
                _resultTitleLabel.Text = $"File gốc đã đạt · Dưới {displayLimit}";
                _resultSizeLabel.Text = FormatMbWithBoundaryBytes(result.OriginalBytes, result.LimitBytes);
                _resultDetailLabel.Text = $"{Path.GetFileName(result.UsableOutputPath)} · Không cần nén thêm";
                _openFileButton.Visible = true;
                _openFolderButton.Visible = true;
                break;

            case FitStatus.NotReached:
                ApplyResultCardTheme(WarnBg, WarnBorder);
                _resultTitleLabel.ForeColor = WarnText;
                string smallMb = FormatMbLabel(result.ResultBytes!.Value / (double)BytesPerDecimalMb) + " MB";
                _resultTitleLabel.Text = $"Chưa đạt dưới {displayLimit} · {smallMb}";
                _resultSizeLabel.Text = FormatMbWithBoundaryBytes(result.ResultBytes.Value, result.LimitBytes);
                if (!string.IsNullOrWhiteSpace(result.UsableOutputPath))
                {
                    _resultDetailLabel.Text = $"Đã lưu bản chưa đạt: {Path.GetFileName(result.UsableOutputPath)}";
                    _openFileButton.Visible = true;
                    _openFolderButton.Visible = true;
                }
                else
                {
                    string extraNote = result.CanRasterizeFallback
                        ? "\nNếu cần xuống nữa, có thể dùng \"Nén mạnh\" (sẽ chuyển trang thành ảnh, mất chọn/tìm chữ và liên kết)."
                        : string.Empty;
                    _resultDetailLabel.Text = $"Nhỏ nhất đã thử từ bản gốc ({result.ResultBytes.Value:N0} byte >= {result.LimitBytes:N0} byte).{extraNote}";
                    _saveSmallestButton.Text = $"Lưu bản {smallMb}";
                    _saveSmallestButton.Visible = true;
                    _rasterFallbackButton.Visible = result.CanRasterizeFallback;
                }
                break;

            case FitStatus.Cancelled:
                ApplyResultCardTheme(BgCard, BorderSubtle);
                _resultTitleLabel.ForeColor = TextPrimary;
                _resultTitleLabel.Text = "Đã hủy thao tác nén";
                _resultSizeLabel.Visible = false;
                _resultDetailLabel.Text = result.Reason;
                break;

            default:
                ApplyResultCardTheme(ErrorBg, ErrorBorder);
                _resultTitleLabel.ForeColor = ErrorText;
                _resultTitleLabel.Text = result.Status switch
                {
                    FitStatus.ProtectedPdf => "PDF được bảo vệ hoặc đã ký số",
                    FitStatus.InvalidOrCorruptFile => "File bị hỏng hoặc sai định dạng",
                    FitStatus.UnsupportedFormat => "Định dạng chưa hỗ trợ",
                    FitStatus.ReadError => "Lỗi đọc file",
                    FitStatus.WriteError => "Lỗi ghi file kết quả",
                    _ => "Không nén được file"
                };
                _resultSizeLabel.Visible = false;
                _resultDetailLabel.Text = result.Reason;
                break;
        }

        _resultIconBox.Invalidate();
        ResumeLayout(performLayout: true);
    }

    private void CommitSmallestOutput()
    {
        if (_lastResult is null || _lastResult.Status != FitStatus.NotReached) return;
        FitResult committed = _fitService.CommitPendingSmallest(_lastResult);
        TryGetLimit(out _, out string displayLimit, out _);
        ShowResult(committed, string.IsNullOrEmpty(displayLimit) ? "mức đã chọn" : displayLimit);
    }

    private void OpenMergeImagesDialog()
    {
        if (_isRunning) return;
        using var dlg = new ImagesToPdfForm();
        if (dlg.ShowDialog(this) == DialogResult.OK &&
            !string.IsNullOrWhiteSpace(dlg.ResultPdfToCompressPath) &&
            File.Exists(dlg.ResultPdfToCompressPath))
        {
            SetSelectedFile(dlg.ResultPdfToCompressPath);
        }
    }

    private void OpenReorderPdfDialog()
    {
        if (_isRunning) return;
        string? initialPdf = !string.IsNullOrWhiteSpace(_selectedFilePath) &&
            FitService.DetectKind(_selectedFilePath) == FitFileKind.Pdf &&
            File.Exists(_selectedFilePath)
            ? _selectedFilePath
            : null;

        using var dlg = new ReorderPagesForm(initialPdf);
        if (dlg.ShowDialog(this) == DialogResult.OK &&
            !string.IsNullOrWhiteSpace(dlg.ResultPdfToCompressPath) &&
            File.Exists(dlg.ResultPdfToCompressPath))
        {
            SetSelectedFile(dlg.ResultPdfToCompressPath);
        }
    }

    private void OpenBatchCompressDialog()
    {
        if (_isRunning) return;
        using var dlg = new BatchCompressForm();
        dlg.ShowDialog(this);
    }

    private void OpenResultFile()
        => UiTheme.SafeOpenOutputFile(this, _lastResult?.UsableOutputPath);

    private void OpenResultFolder()
        => UiTheme.SafeOpenFolderSelect(this, _lastResult?.UsableOutputPath);

    private static string FormatMbLabel(double mb)
        => mb.ToString("0.###", CultureInfo.GetCultureInfo("vi-VN"));

    private static string FormatMbWithBytesHint(long bytes, long? limitBytes)
    {
        string mbStr = (bytes / (double)BytesPerDecimalMb).ToString("0.00", CultureInfo.GetCultureInfo("vi-VN")) + " MB";
        if (limitBytes is long lim && IsNearBoundary(bytes, lim))
        {
            return $"{mbStr} ({bytes:N0} byte)";
        }
        return mbStr;
    }

    private static string FormatMbWithBoundaryBytes(long bytes, long limitBytes)
    {
        string mbStr = (bytes / (double)BytesPerDecimalMb).ToString("0.00", CultureInfo.GetCultureInfo("vi-VN")) + " MB";
        if (IsNearBoundary(bytes, limitBytes))
        {
            return $"{mbStr} ({bytes:N0} byte)";
        }
        return mbStr;
    }

    private static bool IsNearBoundary(long bytes, long limitBytes)
    {
        if (limitBytes <= 0) return false;
        long diff = Math.Abs(limitBytes - bytes);
        return diff <= Math.Max(50_000L, limitBytes / 20);
    }

    private void ApplyResultCardTheme(Color backColor, Color borderColor)
    {
        _resultCard.BackColor = backColor;
        _resultCard.Tag = borderColor;
        _resultCard.Invalidate();
    }

    private static Panel CreateRoundedBorderPanel(Color backColor, Color borderColor, Padding padding)
    {
        var panel = new Panel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = backColor,
            Padding = padding,
            Tag = borderColor
        };
        panel.Paint += (_, e) =>
        {
            Color bColor = panel.Tag is Color c ? c : BorderSubtle;
            using var pen = new Pen(bColor, 1f);
            var rect = new Rectangle(0, 0, panel.ClientSize.Width - 1, panel.ClientSize.Height - 1);
            e.Graphics.DrawRectangle(pen, rect);
        };
        return panel;
    }

    private static Button CreatePresetButton(string text, int tabIndex)
    {
        var btn = new Button
        {
            Text = text,
            Height = 40,
            Dock = DockStyle.Fill,
            FlatStyle = FlatStyle.Flat,
            BackColor = BgCard,
            ForeColor = TextPrimary,
            Font = new Font("Segoe UI", 10f, FontStyle.Regular),
            Cursor = Cursors.Hand,
            TabIndex = tabIndex
        };
        btn.FlatAppearance.BorderColor = BorderSubtle;
        btn.FlatAppearance.BorderSize = 1;
        return btn;
    }

    private static void StylePresetButton(Button btn, bool selected)
    {
        if (selected)
        {
            btn.BackColor = BrandBlueTint;
            btn.ForeColor = BrandBlue;
            btn.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
            btn.FlatAppearance.BorderColor = BrandBlue;
            btn.FlatAppearance.BorderSize = 2;
        }
        else
        {
            btn.BackColor = BgCard;
            btn.ForeColor = TextPrimary;
            btn.Font = new Font("Segoe UI", 10f, FontStyle.Regular);
            btn.FlatAppearance.BorderColor = BorderSubtle;
            btn.FlatAppearance.BorderSize = 1;
        }
    }

    private static Button CreateSecondaryButton(string text, int width)
    {
        var btn = new Button
        {
            Text = text,
            Width = width,
            Height = 36,
            FlatStyle = FlatStyle.Flat,
            BackColor = BgCard,
            ForeColor = TextPrimary,
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular),
            Cursor = Cursors.Hand
        };
        btn.FlatAppearance.BorderColor = BorderSubtle;
        btn.FlatAppearance.BorderSize = 1;
        return btn;
    }

    private void PaintFileBadge(object? sender, PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new Rectangle(2, 2, _fileBadgeBox.Width - 5, _fileBadgeBox.Height - 5);
        using var bgBrush = new SolidBrush(Color.White);
        using var borderPen = new Pen(BrandBlue, 1.5f);
        g.FillRectangle(bgBrush, rect);
        g.DrawRectangle(borderPen, rect);

        FitFileKind kind = string.IsNullOrEmpty(_selectedFilePath)
            ? FitFileKind.Unknown
            : FitService.DetectKind(_selectedFilePath);
        string tag = kind switch
        {
            FitFileKind.Pdf => "PDF",
            FitFileKind.Jpeg => "JPG",
            FitFileKind.Png => "PNG",
            _ => "FILE"
        };
        Color tagColor = kind == FitFileKind.Pdf ? Color.FromArgb(185, 28, 28) : BrandBlue;
        using var textBrush = new SolidBrush(tagColor);
        using var tagFont = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(tag, tagFont, textBrush, rect, sf);
    }

    private void PaintResultIcon(object? sender, PaintEventArgs e)
    {
        if (_lastResult is null) return;
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new Rectangle(2, 2, 22, 22);

        Color ringColor = _lastResult.Status switch
        {
            FitStatus.Success or FitStatus.AlreadyUnderLimit => SuccessIcon,
            FitStatus.NotReached => WarnText,
            FitStatus.Cancelled => TextMuted,
            _ => ErrorText
        };

        using var pen = new Pen(ringColor, 2f);
        g.DrawEllipse(pen, rect);

        if (_lastResult.Status is FitStatus.Success or FitStatus.AlreadyUnderLimit)
        {
            g.DrawLines(pen, new[] { new Point(7, 13), new Point(11, 17), new Point(19, 9) });
        }
        else if (_lastResult.Status == FitStatus.NotReached)
        {
            g.DrawLine(pen, 13, 7, 13, 14);
            g.DrawLine(pen, 13, 17, 13, 18);
        }
        else
        {
            g.DrawLine(pen, 9, 9, 17, 17);
            g.DrawLine(pen, 17, 9, 9, 17);
        }
    }
}
