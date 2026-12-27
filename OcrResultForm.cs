using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace QuickShot;

/// <summary>
/// Clean, Apple-HIG inspired dark floating result panel for offline OCR text extraction.
/// </summary>
public sealed class OcrResultForm : Form
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    private static readonly Color BgWindow = Color.FromArgb(28, 28, 30);
    private static readonly Color BgSurface = Color.FromArgb(38, 38, 42);
    private static readonly Color BgBtnSecondary = Color.FromArgb(52, 52, 58);
    private static readonly Color AccentGreen = Color.FromArgb(7, 193, 96);
    private static readonly Color TextPrimary = Color.FromArgb(245, 245, 247);
    private static readonly Color TextSecondary = Color.FromArgb(158, 158, 166);

    private readonly Bitmap _sourceImage;
    private readonly Label _statusLabel;
    private readonly RichTextBox _textBox;
    private readonly Button _copyBtn;
    private readonly Button _mergeBtn;
    private readonly Button _retryBtn;
    private readonly Button _closeBtn;

    private string _rawRecognizedText = string.Empty;
    private bool _mergedMode;

    public OcrResultForm(Bitmap sourceImage, Rectangle anchorScreenRect)
    {
        _sourceImage = sourceImage;

        Text = "QuickShot · 文字识别 (OCR)";
        StartPosition = FormStartPosition.Manual;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimizeBox = false;
        MaximizeBox = false;
        TopMost = true;
        BackColor = BgWindow;
        ForeColor = TextPrimary;
        Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular);
        MinimumSize = new Size(440, 300);
        Size = new Size(540, 390);
        KeyPreview = true;

        // Position neatly next to or centered on the captured region
        Screen scr = Screen.FromRectangle(anchorScreenRect);
        int x = anchorScreenRect.Right + 14;
        if (x + Width > scr.WorkingArea.Right)
        {
            x = anchorScreenRect.Left + (anchorScreenRect.Width - Width) / 2;
        }
        int y = anchorScreenRect.Top + (anchorScreenRect.Height - Height) / 2;
        x = Math.Clamp(x, scr.WorkingArea.Left + 12, Math.Max(scr.WorkingArea.Left + 12, scr.WorkingArea.Right - Width - 12));
        y = Math.Clamp(y, scr.WorkingArea.Top + 12, Math.Max(scr.WorkingArea.Top + 12, scr.WorkingArea.Bottom - Height - 12));
        Location = new Point(x, y);

        var headerPanel = new Panel
        {
            Dock = DockStyle.Top,
            Height = 38,
            Padding = new Padding(14, 8, 14, 6),
            BackColor = BgWindow
        };

        _statusLabel = new Label
        {
            Dock = DockStyle.Fill,
            Text = "正在离线识别文字...",
            ForeColor = TextSecondary,
            Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Regular),
            TextAlign = ContentAlignment.MiddleLeft
        };
        headerPanel.Controls.Add(_statusLabel);

        var editorContainer = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(14, 0, 14, 10),
            BackColor = BgWindow
        };

        _textBox = new RichTextBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            BackColor = BgSurface,
            ForeColor = TextPrimary,
            Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Regular),
            DetectUrls = false,
            WordWrap = true,
            ScrollBars = RichTextBoxScrollBars.Vertical,
            ReadOnly = false
        };
        var editorBorder = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(10),
            BackColor = BgSurface
        };
        editorBorder.Controls.Add(_textBox);
        editorContainer.Controls.Add(editorBorder);

        var footerPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 52,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(14, 8, 14, 10),
            BackColor = BgWindow,
            WrapContents = false
        };

        _copyBtn = CreateButton("复制全部", AccentGreen, Color.White, isPrimary: true);
        _copyBtn.Click += (_, _) => CopyAllText();

        _mergeBtn = CreateButton("合并换行", BgBtnSecondary, TextPrimary, isPrimary: false);
        _mergeBtn.Click += (_, _) => ToggleMergeLines();

        _retryBtn = CreateButton("重新识别", BgBtnSecondary, TextPrimary, isPrimary: false);
        _retryBtn.Click += (_, _) => _ = RunOcrAsync();

        _closeBtn = CreateButton("关闭", BgBtnSecondary, TextSecondary, isPrimary: false);
        _closeBtn.Click += (_, _) => Close();

        footerPanel.Controls.Add(_copyBtn);
        footerPanel.Controls.Add(_mergeBtn);
        footerPanel.Controls.Add(_retryBtn);
        footerPanel.Controls.Add(_closeBtn);

        Controls.Add(editorContainer);
        Controls.Add(headerPanel);
        Controls.Add(footerPanel);

        Shown += (_, _) => _ = RunOcrAsync();
    }

    private static Button CreateButton(string text, Color bg, Color fg, bool isPrimary)
    {
        var btn = new Button
        {
            Text = text,
            AutoSize = true,
            MinimumSize = new Size(isPrimary ? 96 : 82, 32),
            FlatStyle = FlatStyle.Flat,
            BackColor = bg,
            ForeColor = fg,
            Cursor = Cursors.Hand,
            Margin = new Padding(8, 0, 0, 0),
            Font = new Font("Microsoft YaHei UI", 9f, isPrimary ? FontStyle.Bold : FontStyle.Regular)
        };
        btn.FlatAppearance.BorderSize = isPrimary ? 0 : 1;
        btn.FlatAppearance.BorderColor = Color.FromArgb(72, 72, 78);
        return btn;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1;
        DwmSetWindowAttribute(Handle, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
        int round = DwmwcpRound;
        DwmSetWindowAttribute(Handle, DwmwaWindowCornerPreference, ref round, sizeof(int));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Control && e.Shift && e.KeyCode == Keys.C)
        {
            e.Handled = true;
            CopyAllText();
        }
    }

    private async Task RunOcrAsync()
    {
        _statusLabel.Text = "正在调用 Windows 离线 OCR 识别中...";
        _copyBtn.Enabled = false;
        _mergeBtn.Enabled = false;
        _retryBtn.Enabled = false;

        OcrRecognitionResult result = await NativeOcrEngine.RecognizeAsync(_sourceImage);
        if (IsDisposed) return;

        _retryBtn.Enabled = true;

        if (!string.IsNullOrEmpty(result.ErrorMessage))
        {
            _statusLabel.Text = "识别遇到问题";
            _textBox.Text = result.ErrorMessage;
            return;
        }

        if (string.IsNullOrWhiteSpace(result.Text))
        {
            _statusLabel.Text = $"未检测到文字 · 耗时 {result.ElapsedMs} ms";
            _textBox.Text = "（选区内未识别到清晰文字，可尝试放大文字区域后重新识别）";
            return;
        }

        _rawRecognizedText = result.Text;
        _mergedMode = false;
        _mergeBtn.Text = "合并换行";
        _textBox.Text = _rawRecognizedText;
        _statusLabel.Text = $"离线识别完成 · {result.Lines.Count} 行 · {_rawRecognizedText.Length} 字 · {result.ElapsedMs} ms";
        _copyBtn.Enabled = true;
        _mergeBtn.Enabled = true;
    }

    private void ToggleMergeLines()
    {
        if (string.IsNullOrEmpty(_rawRecognizedText)) return;
        _mergedMode = !_mergedMode;
        if (_mergedMode)
        {
            string[] lines = _rawRecognizedText.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
            _textBox.Text = string.Join(" ", lines.Select(l => l.Trim()));
            _mergeBtn.Text = "恢复分段";
        }
        else
        {
            _textBox.Text = _rawRecognizedText;
            _mergeBtn.Text = "合并换行";
        }
    }

    private void CopyAllText()
    {
        string text = _textBox.Text;
        if (string.IsNullOrWhiteSpace(text)) return;

        try
        {
            Clipboard.SetText(text);
            _copyBtn.Text = "已复制";
            var timer = new System.Windows.Forms.Timer { Interval = 1300 };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                timer.Dispose();
                if (!IsDisposed) _copyBtn.Text = "复制全部";
            };
            timer.Start();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"复制文字失败：{ex.Message}", "QuickShot", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _sourceImage.Dispose();
        }
        base.Dispose(disposing);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
