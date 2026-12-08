using System.Diagnostics;
using System.Globalization;
using SizeFit.Core;

namespace SizeFit.UI;

internal static class UiTheme
{
    public static readonly Color BgWindow = Color.FromArgb(245, 247, 250);      // #F5F7FA
    public static readonly Color BgCard = Color.White;
    public static readonly Color BgHeader = Color.White;
    public static readonly Color BorderSubtle = Color.FromArgb(216, 224, 232);  // #D8E0E8
    public static readonly Color TextPrimary = Color.FromArgb(22, 35, 52);      // #162334
    public static readonly Color TextMuted = Color.FromArgb(92, 107, 125);
    public static readonly Color BrandBlue = Color.FromArgb(23, 78, 166);       // #174EA6
    public static readonly Color BrandBlueTint = Color.FromArgb(232, 240, 254);

    public static readonly Color SuccessBg = Color.FromArgb(234, 247, 238);
    public static readonly Color SuccessBorder = Color.FromArgb(167, 223, 183);
    public static readonly Color SuccessText = Color.FromArgb(19, 94, 43);
    public static readonly Color SuccessIcon = Color.FromArgb(24, 128, 56);

    public static readonly Color WarnBg = Color.FromArgb(254, 247, 230);
    public static readonly Color WarnBorder = Color.FromArgb(242, 210, 139);
    public static readonly Color WarnText = Color.FromArgb(138, 83, 0);

    public static readonly Color ErrorBg = Color.FromArgb(252, 236, 236);
    public static readonly Color ErrorBorder = Color.FromArgb(243, 183, 183);
    public static readonly Color ErrorText = Color.FromArgb(158, 28, 28);

    public static Panel CreateHeaderBar(string title, string subtitle)
    {
        var panel = new Panel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = BgHeader,
            Padding = new Padding(22, 16, 22, 14)
        };
        panel.Paint += (_, e) =>
        {
            using var pen = new Pen(BorderSubtle, 1f);
            e.Graphics.DrawLine(pen, 0, panel.Height - 1, panel.Width, panel.Height - 1);
        };

        var stack = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            BackColor = BgHeader
        };
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        stack.Controls.Add(new Label
        {
            Text = title,
            Font = new Font("Segoe UI", 14.5f, FontStyle.Bold),
            ForeColor = TextPrimary,
            AutoSize = true,
            UseMnemonic = false,
            Margin = new Padding(0, 0, 0, 2)
        });
        stack.Controls.Add(new Label
        {
            Text = subtitle,
            Font = new Font("Segoe UI", 9.2f),
            ForeColor = TextMuted,
            AutoSize = true,
            UseMnemonic = false,
            Margin = new Padding(0)
        });

        panel.Controls.Add(stack);
        return panel;
    }

    public static Panel CreateBorderedCard(Color backColor, Color borderColor, Padding padding, DockStyle dock = DockStyle.Top)
    {
        var panel = new Panel
        {
            Dock = dock,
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
            e.Graphics.DrawRectangle(pen, 0, 0, panel.ClientSize.Width - 1, panel.ClientSize.Height - 1);
        };
        return panel;
    }

    public static Button CreatePrimaryButton(string text, int height = 42, int tabIndex = 0)
    {
        var btn = new Button
        {
            Text = text,
            Height = height,
            FlatStyle = FlatStyle.Flat,
            BackColor = BrandBlue,
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 10f, FontStyle.Bold),
            Cursor = Cursors.Hand,
            TabIndex = tabIndex
        };
        btn.FlatAppearance.BorderSize = 0;
        return btn;
    }

    public static Button CreateSecondaryButton(string text, int width = 110, int height = 34, int tabIndex = 0)
    {
        var btn = new Button
        {
            Text = text,
            Width = width,
            Height = height,
            FlatStyle = FlatStyle.Flat,
            BackColor = BgCard,
            ForeColor = TextPrimary,
            Font = new Font("Segoe UI", 9.2f, FontStyle.Regular),
            Cursor = Cursors.Hand,
            TabIndex = tabIndex
        };
        btn.FlatAppearance.BorderColor = BorderSubtle;
        btn.FlatAppearance.BorderSize = 1;
        return btn;
    }

    public static Button CreatePresetButton(string text, int tabIndex)
    {
        var btn = new Button
        {
            Text = text,
            Height = 38,
            Dock = DockStyle.Fill,
            FlatStyle = FlatStyle.Flat,
            BackColor = BgCard,
            ForeColor = TextPrimary,
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular),
            Cursor = Cursors.Hand,
            TabIndex = tabIndex
        };
        btn.FlatAppearance.BorderColor = BorderSubtle;
        btn.FlatAppearance.BorderSize = 1;
        return btn;
    }

    public static void StylePresetButton(Button btn, bool selected)
    {
        if (selected)
        {
            btn.BackColor = BrandBlueTint;
            btn.ForeColor = BrandBlue;
            btn.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            btn.FlatAppearance.BorderColor = BrandBlue;
            btn.FlatAppearance.BorderSize = 2;
        }
        else
        {
            btn.BackColor = BgCard;
            btn.ForeColor = TextPrimary;
            btn.Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);
            btn.FlatAppearance.BorderColor = BorderSubtle;
            btn.FlatAppearance.BorderSize = 1;
        }
    }

    public static string FormatMb(long bytes)
        => (bytes / 1_000_000.0).ToString("0.00", CultureInfo.GetCultureInfo("vi-VN")) + " MB";

    public static void SafeOpenOutputFile(Form owner, string? path)
    {
        if (!SafetyGuards.IsAllowedShellOpenPath(path))
        {
            MessageBox.Show(owner, "Không tìm thấy file kết quả hợp lệ (.pdf/.jpg/.png).", "SizeFit",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = SafetyGuards.NormalizeFullPath(path!),
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, $"Không mở được file: {ex.Message}", "SizeFit", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    public static void SafeOpenFolderSelect(Form owner, string? targetPathOrFolder)
    {
        if (string.IsNullOrWhiteSpace(targetPathOrFolder))
        {
            MessageBox.Show(owner, "Không tìm thấy thư mục.", "SizeFit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string full = SafetyGuards.NormalizeFullPath(targetPathOrFolder);
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "explorer.exe",
                UseShellExecute = false
            };

            if (File.Exists(full))
            {
                psi.ArgumentList.Add($"/select,{full}");
            }
            else if (Directory.Exists(full))
            {
                psi.ArgumentList.Add(full);
            }
            else
            {
                MessageBox.Show(owner, "Thư mục hoặc file không còn tồn tại.", "SizeFit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            Process.Start(psi);
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, $"Không mở được thư mục: {ex.Message}", "SizeFit", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
