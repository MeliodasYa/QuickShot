using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace QuickShot;

public sealed class TrayAppContext : ApplicationContext
{
    private readonly AppSettings _settings;
    private readonly NotifyIcon _notifyIcon;
    private readonly Icon _trayIcon;
    private readonly GlobalHotkeyManager _hotkeyManager;

    private readonly ToolStripMenuItem _captureMenuItem;
    private readonly ToolStripMenuItem _yieldPriorityMenuItem;
    private readonly ToolStripMenuItem _windowSnapMenuItem;
    private readonly ToolStripMenuItem _closeAllPinsMenuItem;
    private readonly ToolStripMenuItem _autoStartMenuItem;
    private readonly Dictionary<HotkeyPreset, ToolStripMenuItem> _hotkeyMenuItems = new();

    private OverlayForm? _activeOverlay;
    private ScrollCaptureSession? _activeScrollSession;
    private readonly List<PinnedImageForm> _pinnedWindows = [];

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
        _hotkeyManager = new GlobalHotkeyManager(
            onTriggered: StartCapture,
            shouldSuppressTrigger: () =>
                _activeOverlay is { IsDisposed: false } ||
                _activeScrollSession is not null);

        _captureMenuItem = new ToolStripMenuItem("立即截图 (Alt + A)");
        _captureMenuItem.Click += (_, _) => ScheduleCapture(120);

        var delayCaptureMenuItem = new ToolStripMenuItem("延迟 3 秒截图");
        delayCaptureMenuItem.Click += (_, _) => ScheduleCapture(3000);

        var hotkeyRoot = new ToolStripMenuItem("全局快捷键");
        AddHotkeyPresetItem(hotkeyRoot, HotkeyPreset.AltA, "Alt + A（默认，同微信）");
        AddHotkeyPresetItem(hotkeyRoot, HotkeyPreset.CtrlAltA, "Ctrl + Alt + A（同 QQ）");
        AddHotkeyPresetItem(hotkeyRoot, HotkeyPreset.F1, "F1（单键极速）");
        AddHotkeyPresetItem(hotkeyRoot, HotkeyPreset.PrintScreen, "PrintScreen");

        _yieldPriorityMenuItem = new ToolStripMenuItem("优先微信 / QQ 截图（热键让位）")
        {
            CheckOnClick = true,
            Checked = _settings.YieldToOtherApps
        };
        _yieldPriorityMenuItem.Click += (_, _) =>
        {
            _settings.YieldToOtherApps = _yieldPriorityMenuItem.Checked;
            _settings.Save();
            ApplyHotkey(_settings.GetHotkeyPreset(), showFeedback: true);
        };

        _windowSnapMenuItem = new ToolStripMenuItem("智能识别窗口与控件")
        {
            CheckOnClick = true,
            Checked = _settings.EnableWindowSnap
        };
        _windowSnapMenuItem.Click += (_, _) =>
        {
            _settings.EnableWindowSnap = _windowSnapMenuItem.Checked;
            _settings.Save();
        };

        _closeAllPinsMenuItem = new ToolStripMenuItem("关闭全部贴图 (0)")
        {
            Enabled = false
        };
        _closeAllPinsMenuItem.Click += (_, _) => CloseAllPins();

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

        var helpMenuItem = new ToolStripMenuItem("快捷键与功能速查");
        helpMenuItem.Click += (_, _) => ShowShortcutCheatSheet();

        var exitMenuItem = new ToolStripMenuItem("退出");
        exitMenuItem.Click += (_, _) => ExitApplication();

        var menu = new ContextMenuStrip();
        menu.Items.AddRange([
            _captureMenuItem,
            delayCaptureMenuItem,
            new ToolStripSeparator(),
            hotkeyRoot,
            _yieldPriorityMenuItem,
            _windowSnapMenuItem,
            _closeAllPinsMenuItem,
            new ToolStripSeparator(),
            _autoStartMenuItem,
            helpMenuItem,
            new ToolStripSeparator(),
            exitMenuItem
        ]);

        _notifyIcon = new NotifyIcon
        {
            Icon = _trayIcon,
            Text = "QuickShot - Alt+A 截图",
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

        ApplyHotkey(_settings.GetHotkeyPreset(), showFeedback: false);
    }

    private void AddHotkeyPresetItem(ToolStripMenuItem root, HotkeyPreset preset, string text)
    {
        var item = new ToolStripMenuItem(text);
        item.Click += (_, _) => ApplyHotkey(preset, showFeedback: true);
        _hotkeyMenuItems[preset] = item;
        root.DropDownItems.Add(item);
    }

    private void ApplyHotkey(HotkeyPreset preset, bool showFeedback)
    {
        bool yieldMode = _settings.YieldToOtherApps;
        bool ok = _hotkeyManager.Register(preset, yieldMode, out bool usedFallbackHook, out int win32Err);
        foreach (var kv in _hotkeyMenuItems)
        {
            kv.Value.Checked = kv.Key == preset;
        }
        _yieldPriorityMenuItem.Checked = yieldMode;

        string label = GlobalHotkeyManager.GetDisplayLabel(preset);
        _captureMenuItem.Text = yieldMode ? $"立即截图 ({label} 兜底)" : $"立即截图 ({label})";

        string tooltip = ok
            ? (yieldMode ? $"QuickShot - {label}（优先微信/QQ）" : $"QuickShot - {label} 截图")
            : "QuickShot - 点击截图（热键注册失败）";
        _notifyIcon.Text = tooltip.Length > 63 ? tooltip[..63] : tooltip;

        _settings.SetHotkeyPreset(preset);
        _settings.Save();

        if (!ok)
        {
            _notifyIcon.ShowBalloonTip(3500, "QuickShot 快捷键注册失败", $"无法注册 {label}（错误码 {win32Err}），请尝试切换其他快捷键。", ToolTipIcon.Warning);
        }
        else if (showFeedback)
        {
            string modeNote = yieldMode
                ? "（低优先级让位：优先微信/QQ，未占用时自动触发）"
                : (usedFallbackHook ? "（强接管模式：覆盖系统占用）" : "（原生热键模式）");
            _notifyIcon.ShowBalloonTip(2400, "QuickShot 快捷键已更新", $"当前快捷键：{label}{modeNote}", ToolTipIcon.Info);
        }
    }

    private void ScheduleCapture(int delayMs = 120)
    {
        if (_activeOverlay is { IsDisposed: false })
        {
            _activeOverlay.Activate();
            return;
        }

        if (_activeScrollSession is not null)
        {
            return;
        }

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
        if (_activeScrollSession is not null)
        {
            return;
        }

        try
        {
            _activeOverlay = OverlayForm.CaptureScreenAndCreate(
                _settings,
                notifySaved: savedPath =>
                {
                    _notifyIcon.ShowBalloonTip(2500, "截图已保存", Path.GetFileName(savedPath), ToolTipIcon.Info);
                },
                notifyInfo: infoMsg =>
                {
                    _notifyIcon.ShowBalloonTip(2000, "QuickShot", infoMsg, ToolTipIcon.Info);
                },
                notifyError: errorMessage =>
                {
                    _notifyIcon.ShowBalloonTip(3000, "QuickShot", errorMessage, ToolTipIcon.Warning);
                },
                onPinRequested: ShowPinnedImage,
                onOcrRequested: ShowOcrDialog,
                onScrollCaptureRequested: StartScrollCapture);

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

    private void ShowPinnedImage(Bitmap bmp, Rectangle screenRect)
    {
        var pin = new PinnedImageForm(
            bmp,
            screenRect,
            _settings,
            onOcrRequested: ShowOcrDialog,
            onCloseAllPins: CloseAllPins,
            notifyInfo: msg => _notifyIcon.ShowBalloonTip(2000, "QuickShot", msg, ToolTipIcon.Info));

        pin.FormClosed += (_, _) =>
        {
            _pinnedWindows.Remove(pin);
            UpdatePinsMenuItem();
        };

        _pinnedWindows.Add(pin);
        UpdatePinsMenuItem();
        pin.Show();
    }

    private void ShowOcrDialog(Bitmap bmp, Rectangle screenRect)
    {
        var dlg = new OcrResultForm(bmp, screenRect);
        dlg.Show();
        dlg.Activate();
    }

    private void StartScrollCapture(Bitmap initialFrame, Rectangle screenRect)
    {
        _activeScrollSession?.Dispose();
        _activeScrollSession = new ScrollCaptureSession(
            initialFrame,
            screenRect,
            _settings,
            notifySaved: savedPath => _notifyIcon.ShowBalloonTip(2500, "长截图已保存", Path.GetFileName(savedPath), ToolTipIcon.Info),
            notifyInfo: msg => _notifyIcon.ShowBalloonTip(2200, "QuickShot", msg, ToolTipIcon.Info),
            notifyError: err => _notifyIcon.ShowBalloonTip(3000, "QuickShot", err, ToolTipIcon.Warning),
            onPinRequested: ShowPinnedImage,
            onSessionEnded: () => _activeScrollSession = null);
    }

    private void CloseAllPins()
    {
        foreach (PinnedImageForm pin in _pinnedWindows.ToList())
        {
            pin.Close();
        }
        _pinnedWindows.Clear();
        UpdatePinsMenuItem();
    }

    private void UpdatePinsMenuItem()
    {
        int count = _pinnedWindows.Count;
        _closeAllPinsMenuItem.Text = $"关闭全部贴图 ({count})";
        _closeAllPinsMenuItem.Enabled = count > 0;
    }

    private void ShowShortcutCheatSheet()
    {
        string hotkey = GlobalHotkeyManager.GetDisplayLabel(_hotkeyManager.CurrentPreset);
        string hookMode = _hotkeyManager.YieldToOtherApps
            ? (_hotkeyManager.IsOwnedByAnotherApp()
                ? "低优先级让位中（当前由微信/QQ等应用优先响应）"
                : "低优先级兜底中（当前无冲突，由 QuickShot 响应）")
            : (_hotkeyManager.IsUsingLowLevelHook ? "强接管模式" : "系统原生热键");
        MessageBox.Show(
            $"QuickShot v2.0.1 — QQ/微信级极速截图工具\n\n" +
            $"【触发截图】\n" +
            $"• {hotkey}（当前模式：{hookMode}）或单击托盘图标\n" +
            $"• 鼠标悬停自动吸附窗口与子控件，按 Tab 切换整窗/控件\n" +
            $"• 按 C 复制放大镜当前色值，按 Shift 切换 HEX / RGB\n" +
            $"• 按 Ctrl + A 一键全选当前屏幕\n\n" +
            $"【标注工具】\n" +
            $"• R / 1 矩形（按 Shift 画正方形）   • O / 2 椭圆（按 Shift 画正圆）\n" +
            $"• A / 3 箭头     • P / 4 画笔     • H / 5 荧光笔（Shift 直线）\n" +
            $"• M / 6 马赛克 / 高斯模糊   • T / 7 文字   • N / 8 序号标记\n" +
            $"• Ctrl + Z 撤销   • Ctrl + Y 重做\n\n" +
            $"【高级功能】\n" +
            $"• F3 贴图到桌面（滚轮缩放，Ctrl+滚轮调透明度）\n" +
            $"• Ctrl + O 离线文字识别 OCR（中文/英文）\n" +
            $"• L 滚动长截图（自动滚动 + 手动滚轮拼接）\n" +
            $"• Enter / 双击 / Ctrl + C 完成复制   • Ctrl + S 保存   • Esc / 右键 退出",
            "QuickShot 快捷键速查",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
    }

    private void ExitApplication()
    {
        _hotkeyManager.Dispose();
        _activeScrollSession?.Dispose();
        _activeOverlay?.Close();
        CloseAllPins();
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
