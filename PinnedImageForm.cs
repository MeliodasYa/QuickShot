using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace QuickShot;

/// <summary>
/// QQ/WeChat/Snipaste-grade always-on-top desktop pinned screenshot window.
/// Supports drag-to-move, MouseWheel zoom (20%-400%), Ctrl+MouseWheel opacity (20%-100%),
/// OCR text extraction, copy, save, and multi-pin lifecycle management.
/// </summary>
public sealed class PinnedImageForm : Form
{
    private static readonly Color AccentGreen = Color.FromArgb(7, 193, 96);

    private readonly Bitmap _image;
    private readonly AppSettings _settings;
    private readonly Action<Bitmap, Rectangle>? _onOcrRequested;
    private readonly Action? _onCloseAllPins;
    private readonly Action<string>? _notifyInfo;

    private double _zoom = 1.0;
    private double _opacityLevel = 1.0;
    private bool _dragging;
    private Point _dragCursorStart;
    private Point _dragFormStart;
    private bool _hovered;

    private string? _hudText;
    private readonly System.Windows.Forms.Timer _hudTimer;
    private readonly Font _hudFont = new("Consolas", 11.5f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly ToolStripMenuItem _topMostItem;

    public PinnedImageForm(
        Bitmap image,
        Rectangle screenRect,
        AppSettings settings,
        Action<Bitmap, Rectangle>? onOcrRequested,
        Action? onCloseAllPins,
        Action<string>? notifyInfo)
    {
        _image = image;
        _settings = settings;
        _onOcrRequested = onOcrRequested;
        _onCloseAllPins = onCloseAllPins;
        _notifyInfo = notifyInfo;

        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        DoubleBuffered = true;
        KeyPreview = true;
        Cursor = Cursors.SizeAll;

        // Place directly over the original capture coordinates (+2px border padding)
        Bounds = new Rectangle(screenRect.X - 1, screenRect.Y - 1, image.Width + 2, image.Height + 2);

        _hudTimer = new System.Windows.Forms.Timer { Interval = 1100 };
        _hudTimer.Tick += (_, _) =>
        {
            _hudTimer.Stop();
            _hudText = null;
            Invalidate();
        };

        var menu = new ContextMenuStrip();
        menu.Items.Add("复制图片 (Ctrl+C)", null, (_, _) => CopyImage());
        menu.Items.Add("另存为... (Ctrl+S)", null, (_, _) => SaveImage());
        menu.Items.Add("提取文字 OCR (Ctrl+O)", null, (_, _) => _onOcrRequested?.Invoke((Bitmap)_image.Clone(), Bounds));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("还原 100% 大小 (0)", null, (_, _) => SetZoom(1.0));
        menu.Items.Add("还原 100% 不透明度", null, (_, _) => SetOpacity(1.0));

        _topMostItem = new ToolStripMenuItem("始终置顶")
        {
            CheckOnClick = true,
            Checked = true
        };
        _topMostItem.Click += (_, _) => TopMost = _topMostItem.Checked;
        menu.Items.Add(_topMostItem);

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("关闭此贴图 (Esc)", null, (_, _) => Close());
        menu.Items.Add("关闭全部贴图", null, (_, _) => _onCloseAllPins?.Invoke());

        ContextMenuStrip = menu;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW for crisp visual depth over other windows
            return cp;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.InterpolationMode = _zoom < 1.0 ? InterpolationMode.HighQualityBicubic : InterpolationMode.HighQualityBilinear;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        var imgRect = new Rectangle(1, 1, Math.Max(1, ClientSize.Width - 2), Math.Max(1, ClientSize.Height - 2));
        g.DrawImage(_image, imgRect);

        using var borderPen = new Pen(_hovered ? AccentGreen : Color.FromArgb(140, 90, 90, 98), 1f);
        g.DrawRectangle(borderPen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);

        if (!string.IsNullOrEmpty(_hudText))
        {
            Size sz = TextRenderer.MeasureText(_hudText, _hudFont, Size.Empty, TextFormatFlags.NoPadding);
            var pill = new Rectangle(8, 8, sz.Width + 14, sz.Height + 8);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var bg = new SolidBrush(Color.FromArgb(215, 22, 22, 26));
            g.FillRectangle(bg, pill);
            TextRenderer.DrawText(
                g,
                _hudText,
                _hudFont,
                pill,
                Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hovered = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hovered = false;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left)
        {
            _dragging = true;
            _dragCursorStart = Cursor.Position;
            _dragFormStart = Location;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging)
        {
            Point cur = Cursor.Position;
            Location = new Point(
                _dragFormStart.X + (cur.X - _dragCursorStart.X),
                _dragFormStart.Y + (cur.Y - _dragCursorStart.Y));
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left)
        {
            _dragging = false;
        }
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button == MouseButtons.Left)
        {
            Close();
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        int steps = Math.Sign(e.Delta);
        if (steps == 0) return;

        if ((ModifierKeys & Keys.Control) != 0)
        {
            SetOpacity(_opacityLevel + steps * 0.08);
        }
        else
        {
            double factor = steps > 0 ? 1.1 : 1.0 / 1.1;
            SetZoom(_zoom * factor, e.Location);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Control && e.KeyCode == Keys.C)
        {
            e.Handled = true;
            CopyImage();
        }
        else if (e.Control && e.KeyCode == Keys.S)
        {
            e.Handled = true;
            SaveImage();
        }
        else if (e.Control && e.KeyCode == Keys.O)
        {
            e.Handled = true;
            _onOcrRequested?.Invoke((Bitmap)_image.Clone(), Bounds);
        }
        else if (e.KeyCode is Keys.D0 or Keys.NumPad0)
        {
            e.Handled = true;
            SetZoom(1.0);
        }
    }

    private void SetZoom(double targetZoom, Point? anchorClient = null)
    {
        double clamped = Math.Clamp(targetZoom, 0.2, 4.0);
        if (Math.Abs(clamped - _zoom) < 0.005) return;

        int newW = Math.Max(36, (int)Math.Round(_image.Width * clamped) + 2);
        int newH = Math.Max(36, (int)Math.Round(_image.Height * clamped) + 2);

        if (anchorClient.HasValue && Width > 0 && Height > 0)
        {
            double rx = (double)anchorClient.Value.X / Width;
            double ry = (double)anchorClient.Value.Y / Height;
            int newX = Left + (int)Math.Round((Width - newW) * rx);
            int newY = Top + (int)Math.Round((Height - newH) * ry);
            Bounds = new Rectangle(newX, newY, newW, newH);
        }
        else
        {
            int newX = Left + (Width - newW) / 2;
            int newY = Top + (Height - newH) / 2;
            Bounds = new Rectangle(newX, newY, newW, newH);
        }

        _zoom = clamped;
        ShowHud($"{Math.Round(_zoom * 100)}%");
    }

    private void SetOpacity(double targetOpacity)
    {
        _opacityLevel = Math.Clamp(targetOpacity, 0.2, 1.0);
        Opacity = _opacityLevel;
        ShowHud($"不透明度 {Math.Round(_opacityLevel * 100)}%");
    }

    private void ShowHud(string text)
    {
        _hudText = text;
        _hudTimer.Stop();
        _hudTimer.Start();
        Invalidate();
    }

    private void CopyImage()
    {
        try
        {
            Clipboard.SetDataObject(_image, copy: true, retryTimes: 10, retryDelay: 50);
            ShowHud("已复制");
        }
        catch (Exception ex)
        {
            _notifyInfo?.Invoke($"复制贴图失败：{ex.Message}");
        }
    }

    private void SaveImage()
    {
        using var dialog = new SaveFileDialog
        {
            Title = "保存贴图",
            Filter = "PNG 图片 (*.png)|*.png|JPEG 图片 (*.jpg;*.jpeg)|*.jpg;*.jpeg|BMP 位图 (*.bmp)|*.bmp",
            DefaultExt = "png",
            AddExtension = true,
            InitialDirectory = Directory.Exists(_settings.LastSaveDirectory)
                ? _settings.LastSaveDirectory
                : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            FileName = $"QuickShot_Pin_{DateTime.Now:yyyyMMdd_HHmmss}.png"
        };

        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            string ext = Path.GetExtension(dialog.FileName).ToLowerInvariant();
            ImageFormat fmt = ext switch
            {
                ".jpg" or ".jpeg" => ImageFormat.Jpeg,
                ".bmp" => ImageFormat.Bmp,
                _ => ImageFormat.Png
            };
            try
            {
                _image.Save(dialog.FileName, fmt);
                string? dir = Path.GetDirectoryName(dialog.FileName);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    _settings.LastSaveDirectory = dir;
                    _settings.Save();
                }
                ShowHud("已保存");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"保存贴图失败：{ex.Message}", "QuickShot", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _hudTimer.Dispose();
            _hudFont.Dispose();
            _image.Dispose();
        }
        base.Dispose(disposing);
    }
}
