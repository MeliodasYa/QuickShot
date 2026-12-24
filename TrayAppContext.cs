using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace QuickShot;

public sealed class TrayAppContext : ApplicationContext
{
    private readonly AppSettings _settings;
    private readonly NotifyIcon _notifyIcon;
    private readonly Icon _trayIcon;
    private readonly ToolStripMenuItem _autoStartMenuItem;

    private OverlayForm? _activeOverlay;

    public TrayAppContext()
    {
        _settings = AppSettings.Load();
        if (!_settings.AutoStartInitialized)
        {
            AppSettings.SetAutoStart(true);
            _settings.AutoStartInitialized = true;
            _settings.Save();
        }
        else
        {
            AppSettings.SyncAutoStartPathIfEnabled();
        }
        _trayIcon = CreateTrayIcon();

        var captureMenuItem = new ToolStripMenuItem("立即截图");
        captureMenuItem.Click += (_, _) => ScheduleCapture(120);

        _autoStartMenuItem = new ToolStripMenuItem("开机自启动")
        {
            CheckOnClick = true,
            Checked = AppSettings.IsAutoStartEnabled()
        };
        _autoStartMenuItem.Click += (_, _) =>
        {
            bool target = _autoStartMenuItem.Checked;
            if (!AppSettings.SetAutoStart(target))
            {
                _autoStartMenuItem.Checked = !target;
                _notifyIcon?.ShowBalloonTip(3000, "QuickShot", "设置开机自启动失败，请检查权限。", ToolTipIcon.Warning);
            }
        };

        var exitMenuItem = new ToolStripMenuItem("退出");
        exitMenuItem.Click += (_, _) => ExitApplication();

        var menu = new ContextMenuStrip();
        menu.Items.AddRange([
            captureMenuItem,
            _autoStartMenuItem,
            new ToolStripSeparator(),
            exitMenuItem
        ]);

        _notifyIcon = new NotifyIcon
        {
            Icon = _trayIcon,
            Text = "QuickShot - 点击截图",
            ContextMenuStrip = menu,
            Visible = true
        };
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                StartCapture();
            }
        };
    }

    private void ScheduleCapture(int delayMs = 120)
    {
        if (_activeOverlay is { IsDisposed: false })
        {
            _activeOverlay.Activate();
            return;
        }

        // Brief delay lets the tray context menu or overflow popup dismiss before screen capture.
        var timer = new System.Windows.Forms.Timer { Interval = delayMs };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            timer.Dispose();
            StartCapture();
        };
        timer.Start();
    }

    private void StartCapture()
    {
        if (_activeOverlay is { IsDisposed: false })
        {
            _activeOverlay.Activate();
            return;
        }

        try
        {
            _activeOverlay = OverlayForm.CaptureScreenAndCreate(
                _settings,
                savedPath =>
                {
                    _notifyIcon.ShowBalloonTip(2500, "截图已保存", Path.GetFileName(savedPath), ToolTipIcon.Info);
                },
                errorMessage =>
                {
                    _notifyIcon.ShowBalloonTip(3000, "QuickShot", errorMessage, ToolTipIcon.Warning);
                });
            _activeOverlay.FormClosed += (_, _) =>
            {
                _activeOverlay?.Dispose();
                _activeOverlay = null;
            };
            _activeOverlay.Show();
        }
        catch (Exception ex)
        {
            _activeOverlay?.Dispose();
            _activeOverlay = null;
            _notifyIcon.ShowBalloonTip(3000, "截图启动失败", ex.Message, ToolTipIcon.Warning);
        }
    }

    private void ExitApplication()
    {
        _activeOverlay?.Close();
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _trayIcon.Dispose();
        ExitThread();
    }

    private static Icon CreateTrayIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using (var bgBrush = new SolidBrush(Color.FromArgb(7, 193, 96)))
            using (var path = CreateRoundedRect(new Rectangle(2, 2, 28, 28), 7))
            {
                g.FillPath(bgBrush, path);
            }

            using var pen = new Pen(Color.White, 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            // Viewfinder corners
            g.DrawLines(pen, [new Point(8, 13), new Point(8, 8), new Point(13, 8)]);
            g.DrawLines(pen, [new Point(19, 8), new Point(24, 8), new Point(24, 13)]);
            g.DrawLines(pen, [new Point(24, 19), new Point(24, 24), new Point(19, 24)]);
            g.DrawLines(pen, [new Point(13, 24), new Point(8, 24), new Point(8, 19)]);

            using var centerBrush = new SolidBrush(Color.White);
            g.FillEllipse(centerBrush, 14, 14, 4, 4);
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using Icon temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static GraphicsPath CreateRoundedRect(Rectangle rect, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
