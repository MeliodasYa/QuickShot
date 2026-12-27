using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace QuickShot;

/// <summary>
/// QQ/WeChat-grade scrolling long screenshot session.
/// Renders a hollow click-through emerald border around the target capture region and a sleek
/// floating control bar supporting both automatic scrolling and manual mouse-wheel stitching,
/// with fast overlap template matching that ignores sticky headers and scrollbars.
/// </summary>
public sealed class ScrollCaptureSession : IDisposable
{
    private sealed class HollowFrameForm : Form
    {
        private const int WsExTransparent = 0x20;
        private const int WsExToolWindow = 0x80;
        private const int WsExNoActivate = 0x08000000;
        private static readonly Color KeyColor = Color.FromArgb(255, 0, 255);
        private static readonly Color AccentGreen = Color.FromArgb(7, 193, 96);

        private readonly int _borderPx;

        public HollowFrameForm(Rectangle captureScreenRect, int borderPx = 3)
        {
            _borderPx = borderPx;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = KeyColor;
            TransparencyKey = KeyColor;
            Bounds = new Rectangle(
                captureScreenRect.X - borderPx,
                captureScreenRect.Y - borderPx,
                captureScreenRect.Width + borderPx * 2,
                captureScreenRect.Height + borderPx * 2);
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WsExTransparent | WsExToolWindow | WsExNoActivate;
                return cp;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using var brush = new SolidBrush(AccentGreen);
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            int b = _borderPx;
            e.Graphics.FillRectangle(brush, 0, 0, w, b);
            e.Graphics.FillRectangle(brush, 0, h - b, w, b);
            e.Graphics.FillRectangle(brush, 0, 0, b, h);
            e.Graphics.FillRectangle(brush, w - b, 0, b, h);
        }
    }

    private sealed class ControlBarForm : Form
    {
        private const int DwmwaWindowCornerPreference = 33;
        private const int DwmwcpRound = 2;
        private static readonly Color BgBar = Color.FromArgb(28, 28, 32);
        private static readonly Color BgBtn = Color.FromArgb(48, 48, 54);
        private static readonly Color AccentGreen = Color.FromArgb(7, 193, 96);
        private static readonly Color DangerRed = Color.FromArgb(220, 72, 66);

        public Label StatusLabel { get; }
        public Button AutoScrollBtn { get; }
        public Button UndoBtn { get; }
        public Button PinBtn { get; }
        public Button SaveBtn { get; }
        public Button ConfirmBtn { get; }
        public Button CancelBtn { get; }

        public ControlBarForm(Rectangle captureScreenRect)
        {
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = BgBar;
            ForeColor = Color.White;
            Size = new Size(640, 44);
            KeyPreview = true;

            Screen scr = Screen.FromRectangle(captureScreenRect);
            int x = captureScreenRect.Right - Width;
            int y = captureScreenRect.Bottom + 10;
            if (y + Height > scr.WorkingArea.Bottom - 6)
            {
                y = captureScreenRect.Top - Height - 10;
            }
            if (y < scr.WorkingArea.Top + 6)
            {
                y = scr.WorkingArea.Bottom - Height - 14;
            }
            x = Math.Clamp(x, scr.WorkingArea.Left + 8, Math.Max(scr.WorkingArea.Left + 8, scr.WorkingArea.Right - Width - 8));
            Location = new Point(x, y);

            var panel = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Padding = new Padding(10, 6, 8, 6),
                BackColor = BgBar
            };

            StatusLabel = new Label
            {
                AutoSize = false,
                Size = new Size(176, 30),
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Color.FromArgb(220, 220, 228),
                Font = new Font("Consolas", 9.5f, FontStyle.Regular),
                Text = "长截图就绪"
            };

            AutoScrollBtn = MakeBtn("自动滚动", Color.FromArgb(10, 132, 255), Color.White, 82);
            UndoBtn = MakeBtn("撤销", BgBtn, Color.White, 56);
            PinBtn = MakeBtn("贴图", BgBtn, Color.White, 56);
            SaveBtn = MakeBtn("保存", BgBtn, Color.White, 56);
            CancelBtn = MakeBtn("取消", DangerRed, Color.White, 56);
            ConfirmBtn = MakeBtn("完成", AccentGreen, Color.White, 64);

            panel.Controls.Add(StatusLabel);
            panel.Controls.Add(AutoScrollBtn);
            panel.Controls.Add(UndoBtn);
            panel.Controls.Add(PinBtn);
            panel.Controls.Add(SaveBtn);
            panel.Controls.Add(CancelBtn);
            panel.Controls.Add(ConfirmBtn);
            Controls.Add(panel);
        }

        private static Button MakeBtn(string text, Color bg, Color fg, int width)
        {
            var b = new Button
            {
                Text = text,
                Size = new Size(width, 30),
                FlatStyle = FlatStyle.Flat,
                BackColor = bg,
                ForeColor = fg,
                Cursor = Cursors.Hand,
                Margin = new Padding(6, 0, 0, 0),
                Font = new Font("Microsoft YaHei UI", 8.8f, FontStyle.Bold)
            };
            b.FlatAppearance.BorderSize = 0;
            return b;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int round = DwmwcpRound;
            DwmSetWindowAttribute(Handle, DwmwaWindowCornerPreference, ref round, sizeof(int));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using var pen = new Pen(Color.FromArgb(70, 255, 255, 255), 1f);
            e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }
    }

    private const uint Srccopy = 0x00CC0020;
    private const uint MouseEventfWheel = 0x0800;
    private const int MaxTotalHeight = 24000;

    private readonly Rectangle _captureRect;
    private readonly AppSettings _settings;
    private readonly Action<string>? _notifySaved;
    private readonly Action<string>? _notifyInfo;
    private readonly Action<string>? _notifyError;
    private readonly Action<Bitmap, Rectangle>? _onPinRequested;
    private readonly Action _onSessionEnded;

    private readonly HollowFrameForm _frameForm;
    private readonly ControlBarForm _barForm;
    private readonly System.Windows.Forms.Timer _pollTimer;

    private readonly List<Bitmap> _stitchedStrips = [];
    private Bitmap _lastFullFrame;
    private int _totalHeight;
    private bool _autoScrolling;
    private int _stagnantTicks;
    private bool _disposed;

    public ScrollCaptureSession(
        Bitmap initialFrame,
        Rectangle captureScreenRect,
        AppSettings settings,
        Action<string>? notifySaved,
        Action<string>? notifyInfo,
        Action<string>? notifyError,
        Action<Bitmap, Rectangle>? onPinRequested,
        Action onSessionEnded)
    {
        _captureRect = captureScreenRect;
        _settings = settings;
        _notifySaved = notifySaved;
        _notifyInfo = notifyInfo;
        _notifyError = notifyError;
        _onPinRequested = onPinRequested;
        _onSessionEnded = onSessionEnded;

        _lastFullFrame = (Bitmap)initialFrame.Clone();
        _stitchedStrips.Add(initialFrame);
        _totalHeight = initialFrame.Height;

        _frameForm = new HollowFrameForm(captureScreenRect);
        _barForm = new ControlBarForm(captureScreenRect);

        _barForm.AutoScrollBtn.Click += (_, _) => ToggleAutoScroll();
        _barForm.UndoBtn.Click += (_, _) => UndoLastStrip();
        _barForm.PinBtn.Click += (_, _) => FinishAndPin();
        _barForm.SaveBtn.Click += (_, _) => FinishAndSave();
        _barForm.ConfirmBtn.Click += (_, _) => FinishAndCopy();
        _barForm.CancelBtn.Click += (_, _) => Dispose();
        _barForm.KeyDown += (_, ke) =>
        {
            if (ke.KeyCode == Keys.Escape)
            {
                ke.Handled = true;
                Dispose();
            }
            else if (ke.KeyCode == Keys.Enter)
            {
                ke.Handled = true;
                FinishAndCopy();
            }
        };

        _pollTimer = new System.Windows.Forms.Timer { Interval = 240 };
        _pollTimer.Tick += (_, _) => OnPollTick();

        UpdateStatusLabel();
        _frameForm.Show();
        _barForm.Show();
        _pollTimer.Start();
    }

    private void ToggleAutoScroll()
    {
        _autoScrolling = !_autoScrolling;
        _stagnantTicks = 0;
        _barForm.AutoScrollBtn.Text = _autoScrolling ? "暂停滚动" : "自动滚动";
        if (_autoScrolling)
        {
            // Place cursor inside capture region so wheel events scroll the target view.
            Point center = new(_captureRect.Left + _captureRect.Width / 2, _captureRect.Top + _captureRect.Height / 2);
            Cursor.Position = center;
        }
        UpdateStatusLabel();
    }

    private void OnPollTick()
    {
        if (_disposed) return;

        if (_autoScrolling)
        {
            Point cur = Cursor.Position;
            if (!_captureRect.Contains(cur))
            {
                Cursor.Position = new Point(_captureRect.Left + _captureRect.Width / 2, _captureRect.Top + _captureRect.Height / 2);
            }
            mouse_event(MouseEventfWheel, 0, 0, unchecked((uint)(-360)), UIntPtr.Zero);
        }

        using Bitmap currentFrame = GrabCurrentRect(_captureRect);
        int dy = EstimateVerticalScrollDelta(_lastFullFrame, currentFrame);

        if (dy >= 8)
        {
            _stagnantTicks = 0;
            if (_totalHeight + dy <= MaxTotalHeight)
            {
                // Append the newly revealed bottom band of height dy (respecting sticky footer margin = 0 at end).
                var stripRect = new Rectangle(0, currentFrame.Height - dy, currentFrame.Width, dy);
                Bitmap strip = currentFrame.Clone(stripRect, PixelFormat.Format32bppRgb);
                _stitchedStrips.Add(strip);
                _totalHeight += dy;
                _lastFullFrame.Dispose();
                _lastFullFrame = (Bitmap)currentFrame.Clone();
                UpdateStatusLabel();
            }
            else if (_autoScrolling)
            {
                ToggleAutoScroll();
                _notifyInfo?.Invoke("长截图已达到最大安全高度，自动暂停。");
            }
        }
        else if (_autoScrolling)
        {
            _stagnantTicks++;
            if (_stagnantTicks >= 4)
            {
                ToggleAutoScroll();
                _barForm.StatusLabel.Text = $"{_captureRect.Width}×{_totalHeight} · 已到底部";
            }
        }
    }

    private void UndoLastStrip()
    {
        if (_stitchedStrips.Count <= 1) return;
        Bitmap last = _stitchedStrips[^1];
        _stitchedStrips.RemoveAt(_stitchedStrips.Count - 1);
        _totalHeight -= last.Height;
        last.Dispose();
        UpdateStatusLabel();
    }

    private void UpdateStatusLabel()
    {
        string mode = _autoScrolling ? "滚动中" : "可滚轮";
        _barForm.StatusLabel.Text = $"{_captureRect.Width}×{_totalHeight} · {_stitchedStrips.Count}帧({mode})";
        _barForm.UndoBtn.Enabled = _stitchedStrips.Count > 1;
    }

    private Bitmap BuildStitchedBitmap()
    {
        var result = new Bitmap(_captureRect.Width, Math.Max(1, _totalHeight), PixelFormat.Format32bppRgb);
        using Graphics g = Graphics.FromImage(result);
        int y = 0;
        foreach (Bitmap strip in _stitchedStrips)
        {
            g.DrawImageUnscaled(strip, 0, y);
            y += strip.Height;
        }
        return result;
    }

    private void FinishAndCopy()
    {
        _pollTimer.Stop();
        try
        {
            using Bitmap bmp = BuildStitchedBitmap();
            Clipboard.SetDataObject(bmp, copy: true, retryTimes: 10, retryDelay: 50);
            _notifyInfo?.Invoke($"长截图已复制（{bmp.Width} × {bmp.Height}）");
        }
        catch (Exception ex)
        {
            _notifyError?.Invoke($"复制长截图失败：{ex.Message}");
        }
        Dispose();
    }

    private void FinishAndPin()
    {
        _pollTimer.Stop();
        Bitmap bmp = BuildStitchedBitmap();
        Rectangle target = new(_captureRect.X, _captureRect.Y, Math.Min(bmp.Width, 640), Math.Min(bmp.Height, 760));
        Dispose();
        _onPinRequested?.Invoke(bmp, target);
    }

    private void FinishAndSave()
    {
        _pollTimer.Stop();
        using Bitmap bmp = BuildStitchedBitmap();
        _frameForm.Hide();
        _barForm.Hide();

        using var dialog = new SaveFileDialog
        {
            Title = "保存长截图",
            Filter = "PNG 图片 (*.png)|*.png|JPEG 图片 (*.jpg;*.jpeg)|*.jpg;*.jpeg",
            DefaultExt = "png",
            AddExtension = true,
            InitialDirectory = Directory.Exists(_settings.LastSaveDirectory)
                ? _settings.LastSaveDirectory
                : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            FileName = $"QuickShot_Long_{DateTime.Now:yyyyMMdd_HHmmss}.png"
        };

        if (dialog.ShowDialog() == DialogResult.OK)
        {
            ImageFormat fmt = Path.GetExtension(dialog.FileName).Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
                              Path.GetExtension(dialog.FileName).Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
                ? ImageFormat.Jpeg
                : ImageFormat.Png;
            try
            {
                bmp.Save(dialog.FileName, fmt);
                string? dir = Path.GetDirectoryName(dialog.FileName);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    _settings.LastSaveDirectory = dir;
                    _settings.Save();
                }
                _notifySaved?.Invoke(dialog.FileName);
                Dispose();
                return;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"保存长截图失败：{ex.Message}", "QuickShot", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        _frameForm.Show();
        _barForm.Show();
        _pollTimer.Start();
    }

    /// <summary>
    /// Fast unsafe BGRA32 overlap template matcher.
    /// Takes a horizontal probe strip from the lower-middle of prevFrame (skipping sticky top bars
    /// and right scrollbars) and searches upward in currFrame to determine exact downward scroll delta dy.
    /// </summary>
    private static unsafe int EstimateVerticalScrollDelta(Bitmap prev, Bitmap curr)
    {
        int w = Math.Min(prev.Width, curr.Width);
        int h = Math.Min(prev.Height, curr.Height);
        if (w < 40 || h < 60) return 0;

        int xStart = Math.Min(w / 10, 24);
        int xEnd = Math.Max(xStart + 16, w - Math.Max(28, w / 10)); // exclude right scrollbar
        int xStep = Math.Max(2, (xEnd - xStart) / 96);

        // Template band in prevFrame: near bottom (72% .. 88%) so it stays below sticky headers and above sticky footers.
        int bandH = Math.Clamp(h / 7, 24, 64);
        int prevBandTop = Math.Clamp((int)(h * 0.72), 16, h - bandH - 8);

        BitmapData prevData = prev.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        BitmapData currData = curr.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            byte* pBase = (byte*)prevData.Scan0;
            byte* cBase = (byte*)currData.Scan0;
            int pStride = prevData.Stride;
            int cStride = currData.Stride;

            // Quick static check: if frames are practically identical in the template band, dy = 0.
            double zeroDiff = ComputeBandMad(pBase, pStride, prevBandTop, cBase, cStride, prevBandTop, bandH, xStart, xEnd, xStep, 2);
            if (zeroDiff < 2.2) return 0;

            int bestDy = 0;
            double bestScore = double.MaxValue;
            int maxDy = prevBandTop - Math.Max(8, h / 12);

            // Coarse search (step 2px) then fine refinement (±2px)
            for (int dy = 8; dy <= maxDy; dy += 2)
            {
                int currTop = prevBandTop - dy;
                double mad = ComputeBandMad(pBase, pStride, prevBandTop, cBase, cStride, currTop, bandH, xStart, xEnd, xStep, 3);
                if (mad < bestScore)
                {
                    bestScore = mad;
                    bestDy = dy;
                }
            }

            if (bestDy > 0)
            {
                int fineMin = Math.Max(6, bestDy - 2);
                int fineMax = Math.Min(maxDy, bestDy + 2);
                for (int dy = fineMin; dy <= fineMax; dy++)
                {
                    int currTop = prevBandTop - dy;
                    double mad = ComputeBandMad(pBase, pStride, prevBandTop, cBase, cStride, currTop, bandH, xStart, xEnd, xStep, 1);
                    if (mad < bestScore)
                    {
                        bestScore = mad;
                        bestDy = dy;
                    }
                }
            }

            // Accept match only if mean channel difference per pixel is very low (< 11 out of 255)
            // AND meaningfully better than zero-shift difference.
            return bestScore < 11.0 && bestScore < zeroDiff * 0.55 ? bestDy : 0;
        }
        finally
        {
            prev.UnlockBits(prevData);
            curr.UnlockBits(currData);
        }
    }

    private static unsafe double ComputeBandMad(
        byte* pBase, int pStride, int pTop,
        byte* cBase, int cStride, int cTop,
        int bandH, int xStart, int xEnd, int xStep, int yStep)
    {
        long totalDiff = 0;
        long samples = 0;

        for (int dy = 0; dy < bandH; dy += yStep)
        {
            byte* pRow = pBase + (pTop + dy) * pStride;
            byte* cRow = cBase + (cTop + dy) * cStride;
            for (int x = xStart; x < xEnd; x += xStep)
            {
                int off = x * 4;
                totalDiff += Math.Abs(pRow[off] - cRow[off])
                           + Math.Abs(pRow[off + 1] - cRow[off + 1])
                           + Math.Abs(pRow[off + 2] - cRow[off + 2]);
                samples += 3;
            }
        }

        return samples > 0 ? (double)totalDiff / samples : double.MaxValue;
    }

    private static Bitmap GrabCurrentRect(Rectangle screenRect)
    {
        var bmp = new Bitmap(screenRect.Width, screenRect.Height, PixelFormat.Format32bppRgb);
        IntPtr screenDc = GetDC(IntPtr.Zero);
        try
        {
            using Graphics g = Graphics.FromImage(bmp);
            IntPtr dstDc = g.GetHdc();
            try
            {
                BitBlt(dstDc, 0, 0, screenRect.Width, screenRect.Height, screenDc, screenRect.Left, screenRect.Top, Srccopy);
            }
            finally
            {
                g.ReleaseHdc(dstDc);
            }
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screenDc);
        }
        return bmp;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _pollTimer.Stop();
        _pollTimer.Dispose();
        _frameForm.Close();
        _frameForm.Dispose();
        _barForm.Close();
        _barForm.Dispose();
        _lastFullFrame.Dispose();
        foreach (Bitmap strip in _stitchedStrips)
        {
            strip.Dispose();
        }
        _stitchedStrips.Clear();
        _onSessionEnded();
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(IntPtr hdc, int x, int y, int cx, int cy, IntPtr hdcSrc, int x1, int y1, uint rop);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
