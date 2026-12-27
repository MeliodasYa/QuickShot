using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace QuickShot;

public sealed class OverlayForm : Form
{
    private enum CaptureState
    {
        Hovering,   // QQ/WeChat smart window/UI auto-detection mode
        Selecting,  // Dragging out a custom selection rectangle
        Selected,   // Selection locked; toolbar & annotations active
        Moving,     // Dragging selection box
        Resizing,   // Dragging one of 8 handles
        Drawing     // Actively drawing an annotation stroke/shape
    }

    private enum ResizeHandle
    {
        None,
        TopLeft,
        Top,
        TopRight,
        Right,
        BottomRight,
        Bottom,
        BottomLeft,
        Left
    }

    private enum ToolbarButtonId
    {
        None,
        Rect,
        Ellipse,
        Arrow,
        Brush,
        Highlighter,
        Mosaic,
        Text,
        StepNumber,
        Undo,
        Redo,
        Pin,
        Ocr,
        Scroll,
        Save,
        Cancel,
        Confirm
    }

    private readonly record struct ToolbarItem(
        ToolbarButtonId Id,
        string Tooltip,
        bool PrecededByDivider = false);

    [StructLayout(LayoutKind.Sequential)]
    private struct BlendFunction
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    private const uint Srccopy = 0x00CC0020;
    private const uint Blackness = 0x00000042;
    private const int ColorOnColor = 3;
    private const uint SwpShowWindow = 0x0040;
    private static readonly IntPtr HwndTopmost = new(-1);

    private static readonly Color AccentGreen = Color.FromArgb(7, 193, 96);
    private static readonly Color AccentBlue = Color.FromArgb(10, 132, 255);
    private static readonly Color DangerRed = Color.FromArgb(255, 95, 86);

    private static readonly Color[] PaletteColors =
    [
        Color.FromArgb(255, 59, 48),   // Red
        Color.FromArgb(255, 204, 0),   // Yellow
        Color.FromArgb(7, 193, 96),    // Green
        Color.FromArgb(10, 132, 255),  // Blue
        Color.FromArgb(28, 28, 30),    // Dark Ink
        Color.FromArgb(255, 255, 255)  // White
    ];

    private static readonly ToolbarItem[] ToolbarItems =
    [
        new(ToolbarButtonId.Rect, "矩形 (R)"),
        new(ToolbarButtonId.Ellipse, "椭圆 (O)"),
        new(ToolbarButtonId.Arrow, "箭头 (A)"),
        new(ToolbarButtonId.Brush, "画笔 (P)"),
        new(ToolbarButtonId.Highlighter, "荧光笔 (H)"),
        new(ToolbarButtonId.Mosaic, "马赛克 / 模糊 (M)"),
        new(ToolbarButtonId.Text, "文字 (T)"),
        new(ToolbarButtonId.StepNumber, "序号标记 (N)"),
        new(ToolbarButtonId.Undo, "撤销 (Ctrl+Z)", PrecededByDivider: true),
        new(ToolbarButtonId.Redo, "重做 (Ctrl+Y)"),
        new(ToolbarButtonId.Pin, "贴图到桌面 (F3)", PrecededByDivider: true),
        new(ToolbarButtonId.Ocr, "提取文字 OCR (Ctrl+O)"),
        new(ToolbarButtonId.Scroll, "滚动长截图 (L)"),
        new(ToolbarButtonId.Save, "保存 (Ctrl+S)", PrecededByDivider: true),
        new(ToolbarButtonId.Cancel, "取消 (Esc)"),
        new(ToolbarButtonId.Confirm, "完成复制 (Enter)")
    ];

    private readonly IntPtr _dcFull;
    private readonly IntPtr _bmpFull;
    private readonly IntPtr _oldFull;
    private readonly IntPtr _dcDimmed;
    private readonly IntPtr _bmpDimmed;
    private readonly IntPtr _oldDimmed;
    private readonly IntPtr _dcBack;
    private readonly IntPtr _bmpBack;
    private readonly IntPtr _oldBack;

    private readonly Rectangle _virtualBounds;
    private readonly AppSettings _settings;
    private readonly WindowDetector? _windowDetector;
    private readonly Action<string>? _notifySaved;
    private readonly Action<string>? _notifyInfo;
    private readonly Action<string>? _notifyError;
    private readonly Action<Bitmap, Rectangle>? _onPinRequested;
    private readonly Action<Bitmap, Rectangle>? _onOcrRequested;
    private readonly Action<Bitmap, Rectangle>? _onScrollCaptureRequested;

    // DPI-scaled UI metrics
    private float _dpiScale = 1f;
    private int _handleDrawSize = 7;
    private int _handleHitSize = 15;
    private const int MagnifierSampleSize = 19;
    private int _magnifierZoom = 6;
    private int _magnifierBoxSize = MagnifierSampleSize * 6;
    private int _magnifierInfoHeight = 62;
    private int _toolbarHeight = 40;
    private int _toolbarBtnSize = 32;
    private int _toolbarGap = 2;
    private int _toolbarPadX = 8;
    private int _subBarHeight = 36;
    private float _borderThickness = 2f;

    private Font _uiFont = null!;
    private Font _smallMonoFont = null!;
    private Font _hintFont = null!;
    private Pen _borderPen = null!;
    private Pen _snapBorderPen = null!;
    private Pen _magnifierCrossPen = null!;

    private readonly SolidBrush _handleFillBrush = new(AccentGreen);
    private readonly Pen _handleOutlinePen = new(Color.White, 1.2f);
    private readonly SolidBrush _badgeBgBrush = new(Color.FromArgb(224, 24, 24, 28));
    private readonly SolidBrush _magnifierBgBrush = new(Color.FromArgb(242, 24, 24, 28));
    private readonly Pen _magnifierBorderPen = new(Color.FromArgb(165, 255, 255, 255), 1f);
    private readonly Pen _swatchBorderPen = new(Color.FromArgb(190, Color.White), 1f);
    private readonly SolidBrush _toolbarBgBrush = new(Color.FromArgb(244, 30, 30, 34));
    private readonly Pen _toolbarBorderPen = new(Color.FromArgb(60, 255, 255, 255), 1f);
    private readonly SolidBrush _dividerBrush = new(Color.FromArgb(52, 255, 255, 255));
    private readonly SolidBrush _hoverBtnBrush = new(Color.FromArgb(56, 255, 255, 255));
    private readonly SolidBrush _activeBtnBrush = new(Color.FromArgb(54, 7, 193, 96));
    private readonly SolidBrush _hoverCancelBrush = new(Color.FromArgb(65, 255, 95, 86));
    private readonly SolidBrush _hoverConfirmBrush = new(Color.FromArgb(58, 7, 193, 96));

    // Selection & hover state
    private CaptureState _state = CaptureState.Hovering;
    private Rectangle _hoverCandidate = Rectangle.Empty;
    private bool _hoverIsSubElement;
    private bool _topLevelSnapOnly;
    private bool _pendingDragFromHover;
    private Rectangle _selection = Rectangle.Empty;
    private Point _dragStart;
    private Rectangle _initialSelection;
    private ResizeHandle _activeHandle = ResizeHandle.None;
    private Point _mousePos;
    private bool _hasMousePos;
    private bool _showRgbInMagnifier;

    // Toolbar & sub-bar hit boxes
    private Rectangle _toolbarRect = Rectangle.Empty;
    private readonly Dictionary<ToolbarButtonId, Rectangle> _buttonRects = new();
    private readonly List<int> _dividerXs = [];
    private ToolbarButtonId _hoveredButton = ToolbarButtonId.None;

    private Rectangle _subBarRect = Rectangle.Empty;
    private readonly Rectangle[] _sizeDotRects = new Rectangle[3];
    private readonly Rectangle[] _colorSwatchRects = new Rectangle[6];
    private Rectangle _mosaicPixelBtnRect = Rectangle.Empty;
    private Rectangle _mosaicBlurBtnRect = Rectangle.Empty;
    private int _hoveredSubIndex = -1; // 0..2 size, 10..15 color, 20 pixelate, 21 blur

    // Annotation state
    private AnnotationTool _activeTool = AnnotationTool.None;
    private Color _activeColor;
    private int _strokeSizeIndex;
    private MosaicStyle _mosaicStyle;
    private readonly List<AnnotationItem> _annotations = [];
    private readonly Stack<AnnotationItem> _redoStack = new();
    private AnnotationItem? _inProgressAnnotation;
    private MosaicSurfaceCache? _mosaicCache;

    // Inline IME Text Editor
    private TextBox? _inlineTextBox;
    private Point _inlineTextOrigin;

    private Rectangle _lastMagnifierRect = Rectangle.Empty;
    private Rectangle _lastBadgeRect = Rectangle.Empty;
    private bool _gdiDisposed;

    private OverlayForm(
        IntPtr dcFull, IntPtr bmpFull, IntPtr oldFull,
        IntPtr dcDimmed, IntPtr bmpDimmed, IntPtr oldDimmed,
        IntPtr dcBack, IntPtr bmpBack, IntPtr oldBack,
        Rectangle virtualBounds,
        AppSettings settings,
        WindowDetector? windowDetector,
        Action<string>? notifySaved,
        Action<string>? notifyInfo,
        Action<string>? notifyError,
        Action<Bitmap, Rectangle>? onPinRequested,
        Action<Bitmap, Rectangle>? onOcrRequested,
        Action<Bitmap, Rectangle>? onScrollCaptureRequested)
    {
        _dcFull = dcFull;
        _bmpFull = bmpFull;
        _oldFull = oldFull;
        _dcDimmed = dcDimmed;
        _bmpDimmed = bmpDimmed;
        _oldDimmed = oldDimmed;
        _dcBack = dcBack;
        _bmpBack = bmpBack;
        _oldBack = oldBack;
        _virtualBounds = virtualBounds;
        _settings = settings;
        _windowDetector = windowDetector;
        _notifySaved = notifySaved;
        _notifyInfo = notifyInfo;
        _notifyError = notifyError;
        _onPinRequested = onPinRequested;
        _onOcrRequested = onOcrRequested;
        _onScrollCaptureRequested = onScrollCaptureRequested;

        _activeColor = settings.GetAnnotationColor();
        _strokeSizeIndex = Math.Clamp(settings.StrokeSizeIndex, 0, 2);
        _mosaicStyle = (MosaicStyle)Math.Clamp(settings.MosaicStyleIndex, 0, 1);

        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        Bounds = virtualBounds;
        DoubleBuffered = false;
        KeyPreview = true;
        Cursor = Cursors.Cross;

        SetStyle(
            ControlStyles.Opaque |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint,
            true);

        UpdateDpiMetrics();
    }

    public static OverlayForm CaptureScreenAndCreate(
        AppSettings settings,
        Action<string>? notifySaved = null,
        Action<string>? notifyInfo = null,
        Action<string>? notifyError = null,
        Action<Bitmap, Rectangle>? onPinRequested = null,
        Action<Bitmap, Rectangle>? onOcrRequested = null,
        Action<Bitmap, Rectangle>? onScrollCaptureRequested = null)
    {
        Rectangle virtualBounds = SystemInformation.VirtualScreen;
        int w = Math.Max(1, virtualBounds.Width);
        int h = Math.Max(1, virtualBounds.Height);

        // Snapshot visible window layout right before grabbing desktop pixels (~2ms).
        WindowDetector? detector = settings.EnableWindowSnap
            ? WindowDetector.CaptureCurrentLayout(virtualBounds)
            : null;

        IntPtr screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
        {
            detector?.CancelBackgroundScan();
            throw new InvalidOperationException("无法获取桌面绘制上下文。");
        }

        IntPtr dcFull = IntPtr.Zero, bmpFull = IntPtr.Zero, oldFull = IntPtr.Zero;
        IntPtr dcDimmed = IntPtr.Zero, bmpDimmed = IntPtr.Zero, oldDimmed = IntPtr.Zero;
        IntPtr dcBack = IntPtr.Zero, bmpBack = IntPtr.Zero, oldBack = IntPtr.Zero;

        try
        {
            dcFull = CreateCompatibleDC(screenDc);
            bmpFull = CreateCompatibleBitmap(screenDc, w, h);
            oldFull = SelectObject(dcFull, bmpFull);
            BitBlt(dcFull, 0, 0, w, h, screenDc, virtualBounds.Left, virtualBounds.Top, Srccopy);

            dcDimmed = CreateCompatibleDC(screenDc);
            bmpDimmed = CreateCompatibleBitmap(screenDc, w, h);
            oldDimmed = SelectObject(dcDimmed, bmpDimmed);
            PatBlt(dcDimmed, 0, 0, w, h, Blackness);
            var blend = new BlendFunction
            {
                BlendOp = 0,
                BlendFlags = 0,
                SourceConstantAlpha = 132,
                AlphaFormat = 0
            };
            AlphaBlend(dcDimmed, 0, 0, w, h, dcFull, 0, 0, w, h, blend);

            dcBack = CreateCompatibleDC(screenDc);
            bmpBack = CreateCompatibleBitmap(screenDc, w, h);
            oldBack = SelectObject(dcBack, bmpBack);

            return new OverlayForm(
                dcFull, bmpFull, oldFull,
                dcDimmed, bmpDimmed, oldDimmed,
                dcBack, bmpBack, oldBack,
                virtualBounds, settings, detector,
                notifySaved, notifyInfo, notifyError,
                onPinRequested, onOcrRequested, onScrollCaptureRequested);
        }
        catch
        {
            detector?.CancelBackgroundScan();
            ReleaseGdiPair(dcBack, bmpBack, oldBack);
            ReleaseGdiPair(dcDimmed, bmpDimmed, oldDimmed);
            ReleaseGdiPair(dcFull, bmpFull, oldFull);
            throw;
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private void UpdateDpiMetrics()
    {
        float newScale = Math.Max(1f, DeviceDpi / 96f);
        if (_uiFont is not null && Math.Abs(newScale - _dpiScale) < 0.01f)
        {
            return;
        }

        _dpiScale = newScale;
        _handleDrawSize = Math.Max(7, (int)Math.Round(7 * _dpiScale));
        _handleHitSize = Math.Max(15, (int)Math.Round(15 * _dpiScale));
        _magnifierZoom = Math.Max(6, (int)Math.Round(6 * _dpiScale));
        _magnifierBoxSize = MagnifierSampleSize * _magnifierZoom;
        _magnifierInfoHeight = (int)Math.Round(62 * _dpiScale);
        _toolbarHeight = (int)Math.Round(40 * _dpiScale);
        _toolbarBtnSize = (int)Math.Round(32 * _dpiScale);
        _toolbarGap = Math.Max(2, (int)Math.Round(2 * _dpiScale));
        _toolbarPadX = (int)Math.Round(8 * _dpiScale);
        _subBarHeight = (int)Math.Round(36 * _dpiScale);
        _borderThickness = Math.Max(2f, 2f * _dpiScale);

        _uiFont?.Dispose();
        _smallMonoFont?.Dispose();
        _hintFont?.Dispose();
        _borderPen?.Dispose();
        _snapBorderPen?.Dispose();
        _magnifierCrossPen?.Dispose();

        _uiFont = new Font("Microsoft YaHei UI", 12.5f * _dpiScale, GraphicsUnit.Pixel);
        _smallMonoFont = new Font("Consolas", 12f * _dpiScale, GraphicsUnit.Pixel);
        _hintFont = new Font("Microsoft YaHei UI", 10.5f * _dpiScale, GraphicsUnit.Pixel);
        _borderPen = new Pen(AccentGreen, _borderThickness);
        _snapBorderPen = new Pen(AccentGreen, Math.Max(2.4f, 2.4f * _dpiScale));
        _magnifierCrossPen = new Pen(Color.FromArgb(220, AccentGreen), Math.Max(1f, _dpiScale));
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        SetWindowPos(
            Handle,
            HwndTopmost,
            _virtualBounds.X,
            _virtualBounds.Y,
            _virtualBounds.Width,
            _virtualBounds.Height,
            SwpShowWindow);
        UpdateDpiMetrics();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        UpdateDpiMetrics();
        SetForegroundWindow(Handle);
        Activate();
        Focus();

        Point clientCursor = PointToClient(Cursor.Position);
        _mousePos = clientCursor;
        _hasMousePos = true;

        if (_windowDetector is not null)
        {
            _state = CaptureState.Hovering;
            _hoverCandidate = _windowDetector.HitTest(clientCursor, _topLevelSnapOnly, out _hoverIsSubElement);
        }
        else
        {
            _state = CaptureState.Hovering;
            _hoverCandidate = Rectangle.Empty;
        }

        Invalidate();
    }

    protected override void OnPaintBackground(PaintEventArgs pevent)
    {
        // Opaque surface; skip background erase to eliminate flicker.
    }

    protected override void WndProc(ref Message m)
    {
        const int wmSysCommand = 0x0112;
        const int scKeyMenu = 0xF100;
        if (m.Msg == wmSysCommand && ((int)m.WParam & 0xFFF0) == scKeyMenu)
        {
            // Swallow Alt-release menu activation after triggering capture via Alt+A.
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Rectangle clip = Rectangle.Intersect(e.ClipRectangle, ClientRectangle);
        if (clip.Width <= 0 || clip.Height <= 0) return;

        // 1. Copy pre-baked dimmed desktop for the dirty region.
        BitBlt(_dcBack, clip.X, clip.Y, clip.Width, clip.Height, _dcDimmed, clip.X, clip.Y, Srccopy);

        // 2. Copy crisp original pixels inside the active region (either locked selection or live hovered window).
        Rectangle brightRect = _state == CaptureState.Hovering ? _hoverCandidate : _selection;
        if (brightRect.Width > 0 && brightRect.Height > 0)
        {
            Rectangle selClip = Rectangle.Intersect(brightRect, clip);
            if (!selClip.IsEmpty)
            {
                BitBlt(_dcBack, selClip.X, selClip.Y, selClip.Width, selClip.Height, _dcFull, selClip.X, selClip.Y, Srccopy);
            }
        }

        bool showMagnifier = _hasMousePos && _state is CaptureState.Hovering or CaptureState.Selecting or CaptureState.Resizing;
        Rectangle magOuterRect = Rectangle.Empty;
        Rectangle magZoomRect = Rectangle.Empty;
        Rectangle magInfoRect = Rectangle.Empty;
        int magCenterX = 0;
        int magCenterY = 0;

        if (showMagnifier)
        {
            ComputeMagnifierLayout(_mousePos, out magOuterRect, out magZoomRect, out magInfoRect, out magCenterX, out magCenterY);
            if (magOuterRect.IntersectsWith(clip))
            {
                PatBlt(_dcBack, magZoomRect.X, magZoomRect.Y, magZoomRect.Width, magZoomRect.Height, Blackness);
                BlitMagnifierPixels(_dcBack, magZoomRect, magCenterX, magCenterY);
            }
        }

        // 3. Draw annotations & vector UI onto _dcBack within clip.
        using (Graphics bg = Graphics.FromHdc(_dcBack))
        {
            bg.SetClip(clip);

            // Render committed + in-progress annotations clipped strictly to _selection.
            if (_selection.Width > 0 && _selection.Height > 0 &&
                (_annotations.Count > 0 || _inProgressAnnotation is not null))
            {
                Rectangle annClip = Rectangle.Intersect(_selection, clip);
                if (!annClip.IsEmpty)
                {
                    GraphicsState savedState = bg.Save();
                    bg.SetClip(annClip);
                    bg.SmoothingMode = SmoothingMode.AntiAlias;
                    foreach (AnnotationItem item in _annotations)
                    {
                        item.Render(bg, _mosaicCache, _selection, _dpiScale);
                    }
                    _inProgressAnnotation?.Render(bg, _mosaicCache, _selection, _dpiScale);
                    bg.Restore(savedState);
                }
            }

            // Selection / hover border + handles + dimension badge
            if (brightRect.Width > 0 && brightRect.Height > 0)
            {
                DrawSelectionBorderAndHandles(bg, brightRect, clip, isHoverCandidate: _state == CaptureState.Hovering);
                Rectangle badgeRect = ComputeDimensionBadgeRect(brightRect, out string badgeText);
                _lastBadgeRect = badgeRect;
                if (badgeRect.IntersectsWith(clip))
                {
                    DrawDimensionBadge(bg, badgeRect, badgeText);
                }
            }
            else
            {
                _lastBadgeRect = Rectangle.Empty;
            }

            // Floating QQ/WeChat toolbar + sub-toolbar + tooltip
            if (_state is CaptureState.Selected or CaptureState.Drawing)
            {
                UpdateToolbarBounds();
                if (!_toolbarRect.IsEmpty && _toolbarRect.IntersectsWith(clip))
                {
                    DrawToolbar(bg);
                }
                if (!_subBarRect.IsEmpty && _subBarRect.IntersectsWith(clip))
                {
                    DrawSubToolbar(bg);
                }
                if (_hoveredButton != ToolbarButtonId.None && _state == CaptureState.Selected)
                {
                    DrawToolbarTooltip(bg, _hoveredButton);
                }
            }

            // Magnifier & live color picker
            if (showMagnifier)
            {
                _lastMagnifierRect = magOuterRect;
                if (magOuterRect.IntersectsWith(clip))
                {
                    DrawMagnifierOverlay(bg, magOuterRect, magZoomRect, magInfoRect, magCenterX, magCenterY);
                }
            }
            else
            {
                _lastMagnifierRect = Rectangle.Empty;
            }
        }

        // 4. Atomic blit back buffer -> screen DC.
        IntPtr hdcDest = e.Graphics.GetHdc();
        try
        {
            BitBlt(hdcDest, clip.X, clip.Y, clip.Width, clip.Height, _dcBack, clip.X, clip.Y, Srccopy);
        }
        finally
        {
            e.Graphics.ReleaseHdc(hdcDest);
        }
    }

    private void BlitMagnifierPixels(IntPtr targetDc, Rectangle zoomRect, int centerX, int centerY)
    {
        int half = MagnifierSampleSize / 2;
        int desiredLeft = centerX - half;
        int desiredTop = centerY - half;
        int srcLeft = Math.Max(0, desiredLeft);
        int srcTop = Math.Max(0, desiredTop);
        int srcRight = Math.Min(_virtualBounds.Width, desiredLeft + MagnifierSampleSize);
        int srcBottom = Math.Min(_virtualBounds.Height, desiredTop + MagnifierSampleSize);

        int srcW = srcRight - srcLeft;
        int srcH = srcBottom - srcTop;
        if (srcW <= 0 || srcH <= 0) return;

        int dstX = zoomRect.X + (srcLeft - desiredLeft) * _magnifierZoom;
        int dstY = zoomRect.Y + (srcTop - desiredTop) * _magnifierZoom;
        SetStretchBltMode(targetDc, ColorOnColor);
        StretchBlt(targetDc, dstX, dstY, srcW * _magnifierZoom, srcH * _magnifierZoom, _dcFull, srcLeft, srcTop, srcW, srcH, Srccopy);
    }

    private void DrawSelectionBorderAndHandles(Graphics g, Rectangle sel, Rectangle clip, bool isHoverCandidate)
    {
        int borderExpand = (int)Math.Ceiling(_borderThickness) + _handleDrawSize + 2;
        if (!Rectangle.Inflate(sel, borderExpand, borderExpand).IntersectsWith(clip)) return;

        Pen pen = isHoverCandidate ? _snapBorderPen : _borderPen;
        float inset = pen.Width / 2f;
        g.DrawRectangle(
            pen,
            sel.X + inset,
            sel.Y + inset,
            Math.Max(1f, sel.Width - pen.Width),
            Math.Max(1f, sel.Height - pen.Width));

        if (!isHoverCandidate && _state is CaptureState.Selected or CaptureState.Moving or CaptureState.Resizing or CaptureState.Drawing)
        {
            foreach (Point pt in GetHandleCenters(sel))
            {
                var rect = new Rectangle(
                    pt.X - _handleDrawSize / 2,
                    pt.Y - _handleDrawSize / 2,
                    _handleDrawSize,
                    _handleDrawSize);
                if (!rect.IntersectsWith(clip)) continue;
                g.FillRectangle(_handleFillBrush, rect);
                g.DrawRectangle(_handleOutlinePen, rect);
            }
        }
    }

    private Rectangle ComputeDimensionBadgeRect(Rectangle sel, out string text)
    {
        text = _state == CaptureState.Hovering && _windowDetector is not null
            ? (_hoverIsSubElement ? $"{sel.Width} × {sel.Height} · 控件" : $"{sel.Width} × {sel.Height} · 窗口")
            : $"{sel.Width} × {sel.Height}";

        Size textSize = TextRenderer.MeasureText(text, _smallMonoFont, Size.Empty, TextFormatFlags.NoPadding);
        int padX = (int)Math.Round(16 * _dpiScale);
        int padY = (int)Math.Round(8 * _dpiScale);
        int gap = (int)Math.Round(6 * _dpiScale);
        int badgeW = textSize.Width + padX;
        int badgeH = textSize.Height + padY;

        int x = sel.X;
        int y = sel.Y - badgeH - gap;
        if (y < 4)
        {
            y = sel.Y + gap;
            x = sel.X + gap;
        }
        x = Math.Clamp(x, 4, Math.Max(4, ClientSize.Width - badgeW - 4));
        return new Rectangle(x, y, badgeW, badgeH);
    }

    private void DrawDimensionBadge(Graphics g, Rectangle badgeRect, string text)
    {
        using GraphicsPath path = CreateRoundedRectPath(badgeRect, Math.Max(5, (int)Math.Round(5 * _dpiScale)));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.FillPath(_badgeBgBrush, path);
        g.DrawPath(_toolbarBorderPen, path);
        g.SmoothingMode = SmoothingMode.Default;

        TextRenderer.DrawText(
            g,
            text,
            _smallMonoFont,
            badgeRect,
            Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    private void ComputeMagnifierLayout(
        Point cursor,
        out Rectangle outerRect,
        out Rectangle zoomRect,
        out Rectangle infoRect,
        out int centerX,
        out int centerY)
    {
        centerX = Math.Clamp(cursor.X, 0, Math.Max(0, _virtualBounds.Width - 1));
        centerY = Math.Clamp(cursor.Y, 0, Math.Max(0, _virtualBounds.Height - 1));

        Rectangle screenBounds = GetLocalScreenBounds(cursor);
        int totalW = _magnifierBoxSize + 2;
        int totalH = _magnifierBoxSize + _magnifierInfoHeight + 2;
        int offset = (int)Math.Round(18 * _dpiScale);
        int flipOffset = (int)Math.Round(14 * _dpiScale);

        int boxX = cursor.X + offset;
        int boxY = cursor.Y + offset;
        if (boxX + totalW > screenBounds.Right - 6)
            boxX = cursor.X - totalW - flipOffset;
        if (boxY + totalH > screenBounds.Bottom - 6)
            boxY = cursor.Y - totalH - flipOffset;
        boxX = Math.Clamp(boxX, screenBounds.Left + 4, Math.Max(screenBounds.Left + 4, screenBounds.Right - totalW - 4));
        boxY = Math.Clamp(boxY, screenBounds.Top + 4, Math.Max(screenBounds.Top + 4, screenBounds.Bottom - totalH - 4));

        outerRect = new Rectangle(boxX, boxY, totalW, totalH);
        zoomRect = new Rectangle(boxX + 1, boxY + 1, _magnifierBoxSize, _magnifierBoxSize);
        infoRect = new Rectangle(boxX + 1, boxY + 1 + _magnifierBoxSize, _magnifierBoxSize, _magnifierInfoHeight);
    }

    private Color GetPixelColorAt(int x, int y)
    {
        int cx = Math.Clamp(x, 0, Math.Max(0, _virtualBounds.Width - 1));
        int cy = Math.Clamp(y, 0, Math.Max(0, _virtualBounds.Height - 1));
        uint colorRef = GetPixel(_dcFull, cx, cy);
        return Color.FromArgb(
            (int)(colorRef & 0xFF),
            (int)((colorRef >> 8) & 0xFF),
            (int)((colorRef >> 16) & 0xFF));
    }

    private void DrawMagnifierOverlay(
        Graphics g,
        Rectangle outerRect,
        Rectangle zoomRect,
        Rectangle infoRect,
        int centerX,
        int centerY)
    {
        g.FillRectangle(_magnifierBgBrush, infoRect);

        int half = MagnifierSampleSize / 2;
        int centerPxX = zoomRect.X + half * _magnifierZoom;
        int centerPxY = zoomRect.Y + half * _magnifierZoom;
        g.DrawLine(_magnifierCrossPen, zoomRect.Left, centerPxY + _magnifierZoom / 2, zoomRect.Right, centerPxY + _magnifierZoom / 2);
        g.DrawLine(_magnifierCrossPen, centerPxX + _magnifierZoom / 2, zoomRect.Top, centerPxX + _magnifierZoom / 2, zoomRect.Bottom);
        g.DrawRectangle(_magnifierCrossPen, centerPxX, centerPxY, _magnifierZoom - 1, _magnifierZoom - 1);

        Color pixel = GetPixelColorAt(centerX, centerY);
        string coordText = $"({centerX + _virtualBounds.Left}, {centerY + _virtualBounds.Top})";
        string colorText = _showRgbInMagnifier
            ? $"{pixel.R},{pixel.G},{pixel.B}"
            : $"#{pixel.R:X2}{pixel.G:X2}{pixel.B:X2}";

        int pad = (int)Math.Round(7 * _dpiScale);
        int swatchSize = Math.Max(10, (int)Math.Round(11 * _dpiScale));
        int line1Y = infoRect.Y + (int)Math.Round(4 * _dpiScale);
        int line2Y = infoRect.Y + (int)Math.Round(22 * _dpiScale);
        int line3Y = infoRect.Y + (int)Math.Round(41 * _dpiScale);
        var swatchRect = new Rectangle(infoRect.X + pad, line2Y + (int)Math.Round(1 * _dpiScale), swatchSize, swatchSize);

        using (var swatchBrush = new SolidBrush(pixel))
        {
            g.FillRectangle(swatchBrush, swatchRect);
            g.DrawRectangle(_swatchBorderPen, swatchRect);
        }

        TextRenderer.DrawText(
            g,
            coordText,
            _smallMonoFont,
            new Rectangle(infoRect.X + pad, line1Y, infoRect.Width - pad * 2, (int)Math.Round(16 * _dpiScale)),
            Color.FromArgb(205, 205, 210),
            TextFormatFlags.Left | TextFormatFlags.NoPadding);

        TextRenderer.DrawText(
            g,
            colorText,
            _smallMonoFont,
            new Rectangle(swatchRect.Right + (int)Math.Round(5 * _dpiScale), line2Y, infoRect.Width - swatchSize - pad * 3, (int)Math.Round(16 * _dpiScale)),
            Color.White,
            TextFormatFlags.Left | TextFormatFlags.NoPadding);

        TextRenderer.DrawText(
            g,
            "C 复制色值 · Shift 切换",
            _hintFont,
            new Rectangle(infoRect.X + pad, line3Y, infoRect.Width - pad * 2, (int)Math.Round(16 * _dpiScale)),
            Color.FromArgb(148, 148, 156),
            TextFormatFlags.Left | TextFormatFlags.NoPadding);

        g.DrawRectangle(_magnifierBorderPen, outerRect.X, outerRect.Y, outerRect.Width - 1, outerRect.Height - 1);
    }

    private void UpdateToolbarBounds()
    {
        _buttonRects.Clear();
        _dividerXs.Clear();
        _subBarRect = Rectangle.Empty;

        if (_state is not (CaptureState.Selected or CaptureState.Drawing) || _selection.Width <= 0 || _selection.Height <= 0)
        {
            _toolbarRect = Rectangle.Empty;
            return;
        }

        int divWidth = (int)Math.Round(9 * _dpiScale);
        int totalW = _toolbarPadX * 2;
        for (int i = 0; i < ToolbarItems.Length; i++)
        {
            if (ToolbarItems[i].PrecededByDivider) totalW += divWidth;
            totalW += _toolbarBtnSize;
            if (i < ToolbarItems.Length - 1) totalW += _toolbarGap;
        }

        int totalH = _toolbarHeight;
        bool hasSubBar = _activeTool != AnnotationTool.None;
        int subGap = (int)Math.Round(6 * _dpiScale);
        int combinedH = hasSubBar ? totalH + subGap + _subBarHeight : totalH;

        Rectangle screenBounds = GetLocalScreenBounds(new Point(Math.Clamp(_selection.Right - 1, 0, ClientSize.Width - 1), Math.Clamp(_selection.Bottom - 1, 0, ClientSize.Height - 1)));
        int gap = (int)Math.Round(8 * _dpiScale);
        int edgeMargin = (int)Math.Round(8 * _dpiScale);
        int innerMargin = (int)Math.Round(12 * _dpiScale);

        int x = _selection.Right - totalW;
        int y = _selection.Bottom + gap;
        bool subBarAbove = false;

        if (y + combinedH > screenBounds.Bottom - edgeMargin)
        {
            // Place above selection if not enough room below.
            y = _selection.Top - totalH - gap;
            subBarAbove = true;
            if (y - (hasSubBar ? _subBarHeight + subGap : 0) < screenBounds.Top + edgeMargin)
            {
                // Inside bottom-right corner of selection (e.g. fullscreen capture).
                y = _selection.Bottom - totalH - innerMargin;
                x = _selection.Right - totalW - innerMargin;
                subBarAbove = true;
            }
        }

        x = Math.Clamp(x, screenBounds.Left + edgeMargin, Math.Max(screenBounds.Left + edgeMargin, screenBounds.Right - totalW - edgeMargin));
        y = Math.Clamp(y, screenBounds.Top + edgeMargin, Math.Max(screenBounds.Top + edgeMargin, screenBounds.Bottom - totalH - edgeMargin));

        _toolbarRect = new Rectangle(x, y, totalW, totalH);

        int curX = x + _toolbarPadX;
        int btnY = y + (totalH - _toolbarBtnSize) / 2;
        for (int i = 0; i < ToolbarItems.Length; i++)
        {
            if (ToolbarItems[i].PrecededByDivider)
            {
                _dividerXs.Add(curX + divWidth / 2);
                curX += divWidth;
            }
            _buttonRects[ToolbarItems[i].Id] = new Rectangle(curX, btnY, _toolbarBtnSize, _toolbarBtnSize);
            curX += _toolbarBtnSize + _toolbarGap;
        }

        if (hasSubBar)
        {
            int subW = _activeTool == AnnotationTool.Mosaic
                ? (int)Math.Round(246 * _dpiScale)
                : (int)Math.Round(274 * _dpiScale);

            int subX = x;
            subX = Math.Clamp(subX, screenBounds.Left + edgeMargin, Math.Max(screenBounds.Left + edgeMargin, screenBounds.Right - subW - edgeMargin));
            int subY = subBarAbove ? y - _subBarHeight - subGap : y + totalH + subGap;
            if (subY < screenBounds.Top + edgeMargin) subY = y + totalH + subGap;
            if (subY + _subBarHeight > screenBounds.Bottom - edgeMargin) subY = y - _subBarHeight - subGap;

            _subBarRect = new Rectangle(subX, subY, subW, _subBarHeight);

            int sx = subX + (int)Math.Round(10 * _dpiScale);
            int slotSize = (int)Math.Round(26 * _dpiScale);
            int sy = subY + (_subBarHeight - slotSize) / 2;
            for (int i = 0; i < 3; i++)
            {
                _sizeDotRects[i] = new Rectangle(sx, sy, slotSize, slotSize);
                sx += slotSize + (int)Math.Round(2 * _dpiScale);
            }

            sx += (int)Math.Round(12 * _dpiScale); // divider gap

            if (_activeTool == AnnotationTool.Mosaic)
            {
                int pillW = (int)Math.Round(66 * _dpiScale);
                int pillH = (int)Math.Round(24 * _dpiScale);
                int pillY = subY + (_subBarHeight - pillH) / 2;
                _mosaicPixelBtnRect = new Rectangle(sx, pillY, pillW, pillH);
                _mosaicBlurBtnRect = new Rectangle(sx + pillW + (int)Math.Round(6 * _dpiScale), pillY, pillW, pillH);
            }
            else
            {
                int swatchSlot = (int)Math.Round(26 * _dpiScale);
                for (int i = 0; i < PaletteColors.Length; i++)
                {
                    _colorSwatchRects[i] = new Rectangle(sx, sy, swatchSlot, swatchSlot);
                    sx += swatchSlot + (int)Math.Round(2 * _dpiScale);
                }
            }
        }
    }

    private void DrawToolbar(Graphics g)
    {
        if (_toolbarRect.IsEmpty) return;

        g.SmoothingMode = SmoothingMode.AntiAlias;
        int radius = Math.Max(7, (int)Math.Round(9 * _dpiScale));

        // Soft ambient shadow
        Rectangle shadowRect = new(_toolbarRect.X, _toolbarRect.Y + (int)Math.Round(3 * _dpiScale), _toolbarRect.Width, _toolbarRect.Height);
        using (GraphicsPath sp = CreateRoundedRectPath(shadowRect, radius))
        using (var sb = new SolidBrush(Color.FromArgb(75, 0, 0, 0)))
        {
            g.FillPath(sb, sp);
        }

        using (GraphicsPath bgPath = CreateRoundedRectPath(_toolbarRect, radius))
        {
            g.FillPath(_toolbarBgBrush, bgPath);
            g.DrawPath(_toolbarBorderPen, bgPath);
        }

        // Dividers
        int divTop = _toolbarRect.Y + (int)Math.Round(10 * _dpiScale);
        int divH = _toolbarRect.Height - (int)Math.Round(20 * _dpiScale);
        foreach (int dx in _dividerXs)
        {
            g.FillRectangle(_dividerBrush, dx, divTop, Math.Max(1, (int)Math.Round(_dpiScale)), divH);
        }

        // Buttons
        int innerRadius = Math.Max(4, radius - (int)Math.Round(4 * _dpiScale));
        foreach (ToolbarItem item in ToolbarItems)
        {
            if (!_buttonRects.TryGetValue(item.Id, out Rectangle rect)) continue;

            bool isActive = IsToolButtonActive(item.Id);
            bool isEnabled = IsButtonEnabled(item.Id);
            bool isHovered = _hoveredButton == item.Id && isEnabled;

            if (isActive || isHovered)
            {
                using GraphicsPath btnPath = CreateRoundedRectPath(rect, innerRadius);
                SolidBrush bg = isActive
                    ? _activeBtnBrush
                    : item.Id == ToolbarButtonId.Cancel
                        ? _hoverCancelBrush
                        : item.Id == ToolbarButtonId.Confirm
                            ? _hoverConfirmBrush
                            : _hoverBtnBrush;
                g.FillPath(bg, btnPath);
            }

            Color iconColor = !isEnabled
                ? Color.FromArgb(92, 255, 255, 255)
                : isActive || item.Id == ToolbarButtonId.Confirm
                    ? AccentGreen
                    : item.Id == ToolbarButtonId.Cancel
                        ? DangerRed
                        : Color.FromArgb(240, 240, 245);

            DrawToolIcon(g, item.Id, rect, iconColor);
        }

        g.SmoothingMode = SmoothingMode.Default;
    }

    private void DrawSubToolbar(Graphics g)
    {
        if (_subBarRect.IsEmpty) return;

        g.SmoothingMode = SmoothingMode.AntiAlias;
        int radius = Math.Max(6, (int)Math.Round(8 * _dpiScale));

        using (GraphicsPath bgPath = CreateRoundedRectPath(_subBarRect, radius))
        {
            g.FillPath(_toolbarBgBrush, bgPath);
            g.DrawPath(_toolbarBorderPen, bgPath);
        }

        // 3 Size Dots (Small / Medium / Large)
        float[] dotRadii = [3.0f * _dpiScale, 4.8f * _dpiScale, 6.8f * _dpiScale];
        for (int i = 0; i < 3; i++)
        {
            Rectangle r = _sizeDotRects[i];
            if (_hoveredSubIndex == i)
            {
                using GraphicsPath hp = CreateRoundedRectPath(r, Math.Max(4, (int)Math.Round(5 * _dpiScale)));
                g.FillPath(_hoverBtnBrush, hp);
            }

            float cx = r.X + r.Width / 2f;
            float cy = r.Y + r.Height / 2f;
            float rad = dotRadii[i];
            bool selected = _strokeSizeIndex == i;

            using var fill = new SolidBrush(selected ? AccentGreen : Color.FromArgb(200, 200, 208));
            g.FillEllipse(fill, cx - rad, cy - rad, rad * 2f, rad * 2f);
        }

        // Hairline divider
        int divX = _sizeDotRects[2].Right + (int)Math.Round(6 * _dpiScale);
        g.FillRectangle(_dividerBrush, divX, _subBarRect.Y + (int)Math.Round(9 * _dpiScale), Math.Max(1, (int)Math.Round(_dpiScale)), _subBarRect.Height - (int)Math.Round(18 * _dpiScale));

        if (_activeTool == AnnotationTool.Mosaic)
        {
            DrawSubModePill(g, _mosaicPixelBtnRect, "马赛克", _mosaicStyle == MosaicStyle.Pixelate, _hoveredSubIndex == 20);
            DrawSubModePill(g, _mosaicBlurBtnRect, "高斯模糊", _mosaicStyle == MosaicStyle.Blur, _hoveredSubIndex == 21);
        }
        else
        {
            // 6 Color Swatches
            float swRad = 7.2f * _dpiScale;
            for (int i = 0; i < PaletteColors.Length; i++)
            {
                Rectangle r = _colorSwatchRects[i];
                float cx = r.X + r.Width / 2f;
                float cy = r.Y + r.Height / 2f;
                Color c = PaletteColors[i];
                bool selected = c.ToArgb() == _activeColor.ToArgb();

                if (selected)
                {
                    using var ring = new Pen(Color.White, Math.Max(1.6f, 1.6f * _dpiScale));
                    g.DrawEllipse(ring, cx - swRad - 2.4f * _dpiScale, cy - swRad - 2.4f * _dpiScale, (swRad + 2.4f * _dpiScale) * 2f, (swRad + 2.4f * _dpiScale) * 2f);
                }
                else if (_hoveredSubIndex == 10 + i)
                {
                    using var hoverRing = new Pen(Color.FromArgb(120, 255, 255, 255), Math.Max(1.2f, 1.2f * _dpiScale));
                    g.DrawEllipse(hoverRing, cx - swRad - 2f * _dpiScale, cy - swRad - 2f * _dpiScale, (swRad + 2f * _dpiScale) * 2f, (swRad + 2f * _dpiScale) * 2f);
                }

                using var fill = new SolidBrush(c);
                g.FillEllipse(fill, cx - swRad, cy - swRad, swRad * 2f, swRad * 2f);
                using var edge = new Pen(Color.FromArgb(100, 255, 255, 255), 1f);
                g.DrawEllipse(edge, cx - swRad, cy - swRad, swRad * 2f, swRad * 2f);
            }
        }

        g.SmoothingMode = SmoothingMode.Default;
    }

    private void DrawSubModePill(Graphics g, Rectangle rect, string label, bool selected, bool hovered)
    {
        int r = Math.Max(5, (int)Math.Round(5 * _dpiScale));
        using GraphicsPath p = CreateRoundedRectPath(rect, r);
        if (selected)
        {
            g.FillPath(_activeBtnBrush, p);
            using var border = new Pen(AccentGreen, 1f);
            g.DrawPath(border, p);
        }
        else if (hovered)
        {
            g.FillPath(_hoverBtnBrush, p);
        }

        TextRenderer.DrawText(
            g,
            label,
            _hintFont,
            rect,
            selected ? AccentGreen : Color.FromArgb(225, 225, 232),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    private void DrawToolbarTooltip(Graphics g, ToolbarButtonId id)
    {
        if (!_buttonRects.TryGetValue(id, out Rectangle btnRect)) return;
        string text = ToolbarItems.First(t => t.Id == id).Tooltip;
        Size sz = TextRenderer.MeasureText(text, _hintFont, Size.Empty, TextFormatFlags.NoPadding);
        int padX = (int)Math.Round(12 * _dpiScale);
        int padY = (int)Math.Round(6 * _dpiScale);
        int tipW = sz.Width + padX;
        int tipH = sz.Height + padY;

        int tipX = Math.Clamp(btnRect.X + btnRect.Width / 2 - tipW / 2, 6, Math.Max(6, ClientSize.Width - tipW - 6));
        int tipY = _toolbarRect.Y - tipH - (int)Math.Round(6 * _dpiScale);
        if (!_subBarRect.IsEmpty && _subBarRect.Y < _toolbarRect.Y)
        {
            tipY = _toolbarRect.Bottom + (int)Math.Round(6 * _dpiScale);
        }
        if (tipY < 6) tipY = _toolbarRect.Bottom + (int)Math.Round(6 * _dpiScale);
        if (tipY + tipH > ClientSize.Height - 6) tipY = _toolbarRect.Y - tipH - (int)Math.Round(6 * _dpiScale);

        var tipRect = new Rectangle(tipX, tipY, tipW, tipH);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (GraphicsPath path = CreateRoundedRectPath(tipRect, Math.Max(4, (int)Math.Round(5 * _dpiScale))))
        {
            g.FillPath(_badgeBgBrush, path);
            g.DrawPath(_toolbarBorderPen, path);
        }
        g.SmoothingMode = SmoothingMode.Default;

        TextRenderer.DrawText(
            g,
            text,
            _hintFont,
            tipRect,
            Color.FromArgb(242, 242, 247),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    private void DrawToolIcon(Graphics g, ToolbarButtonId id, Rectangle rect, Color color)
    {
        float cx = rect.X + rect.Width / 2f;
        float cy = rect.Y + rect.Height / 2f;
        float s = _dpiScale;
        float stroke = Math.Max(1.6f, 1.65f * s);
        using var pen = new Pen(color, stroke)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        using var brush = new SolidBrush(color);

        switch (id)
        {
            case ToolbarButtonId.Rect:
                g.DrawRectangle(pen, cx - 7 * s, cy - 5.5f * s, 14 * s, 11 * s);
                break;

            case ToolbarButtonId.Ellipse:
                g.DrawEllipse(pen, cx - 7 * s, cy - 5.5f * s, 14 * s, 11 * s);
                break;

            case ToolbarButtonId.Arrow:
                g.DrawLine(pen, cx - 6.5f * s, cy + 5.5f * s, cx + 6 * s, cy - 5.5f * s);
                g.DrawLine(pen, cx + 6 * s, cy - 5.5f * s, cx + 0.5f * s, cy - 5.5f * s);
                g.DrawLine(pen, cx + 6 * s, cy - 5.5f * s, cx + 6 * s, cy);
                break;

            case ToolbarButtonId.Brush:
                // Pen nib / wavy pencil
                g.DrawLine(pen, cx - 6 * s, cy + 6 * s, cx + 5.5f * s, cy - 5.5f * s);
                g.DrawLine(pen, cx + 2.5f * s, cy - 6.5f * s, cx + 6.5f * s, cy - 2.5f * s);
                g.DrawLine(pen, cx - 6.5f * s, cy + 6.5f * s, cx - 3 * s, cy + 5.5f * s);
                break;

            case ToolbarButtonId.Highlighter:
                // Chisel marker + highlight bar
                using (var hlPen = new Pen(Color.FromArgb(145, color), 3.2f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawLine(hlPen, cx - 6.5f * s, cy + 5.5f * s, cx + 6.5f * s, cy + 5.5f * s);
                }
                g.DrawLine(pen, cx - 3 * s, cy + 3 * s, cx + 4 * s, cy - 6 * s);
                g.DrawLine(pen, cx + 4 * s, cy - 6 * s, cx + 6.5f * s, cy - 3.5f * s);
                g.DrawLine(pen, cx + 6.5f * s, cy - 3.5f * s, cx - 0.5f * s, cy + 3 * s);
                break;

            case ToolbarButtonId.Mosaic:
                // 3x3 checkerboard grid
                float cell = 4.2f * s;
                float gx = cx - cell * 1.5f;
                float gy = cy - cell * 1.5f;
                for (int r = 0; r < 3; r++)
                {
                    for (int c = 0; c < 3; c++)
                    {
                        if ((r + c) % 2 == 0)
                        {
                            g.FillRectangle(brush, gx + c * cell, gy + r * cell, cell - 0.5f, cell - 0.5f);
                        }
                        else
                        {
                            using var faint = new SolidBrush(Color.FromArgb(80, color));
                            g.FillRectangle(faint, gx + c * cell, gy + r * cell, cell - 0.5f, cell - 0.5f);
                        }
                    }
                }
                break;

            case ToolbarButtonId.Text:
                g.DrawLine(pen, cx - 6 * s, cy - 6 * s, cx + 6 * s, cy - 6 * s);
                g.DrawLine(pen, cx, cy - 6 * s, cx, cy + 6.5f * s);
                g.DrawLine(pen, cx - 2.5f * s, cy + 6.5f * s, cx + 2.5f * s, cy + 6.5f * s);
                break;

            case ToolbarButtonId.StepNumber:
                g.DrawEllipse(pen, cx - 6.8f * s, cy - 6.8f * s, 13.6f * s, 13.6f * s);
                using (var numFont = new Font("Segoe UI", 9.5f * s, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString("1", numFont, brush, new RectangleF(cx - 7 * s, cy - 7 * s, 14 * s, 14 * s), sf);
                }
                break;

            case ToolbarButtonId.Undo:
                g.DrawArc(pen, cx - 5.5f * s, cy - 3.5f * s, 11 * s, 9 * s, 210, 210);
                g.DrawLine(pen, cx - 6 * s, cy - 1.5f * s, cx - 2 * s, cy - 5 * s);
                g.DrawLine(pen, cx - 6 * s, cy - 1.5f * s, cx - 1.8f * s, cy + 0.8f * s);
                break;

            case ToolbarButtonId.Redo:
                g.DrawArc(pen, cx - 5.5f * s, cy - 3.5f * s, 11 * s, 9 * s, 120, 210);
                g.DrawLine(pen, cx + 6 * s, cy - 1.5f * s, cx + 2 * s, cy - 5 * s);
                g.DrawLine(pen, cx + 6 * s, cy - 1.5f * s, cx + 1.8f * s, cy + 0.8f * s);
                break;

            case ToolbarButtonId.Pin:
                // Pushpin icon
                g.DrawLine(pen, cx - 4 * s, cy - 6 * s, cx + 4 * s, cy - 6 * s);
                g.DrawLine(pen, cx - 2.5f * s, cy - 6 * s, cx - 2.5f * s, cy - 0.5f * s);
                g.DrawLine(pen, cx + 2.5f * s, cy - 6 * s, cx + 2.5f * s, cy - 0.5f * s);
                g.DrawLine(pen, cx - 5.5f * s, cy + 1 * s, cx + 5.5f * s, cy + 1 * s);
                g.DrawLine(pen, cx, cy + 1 * s, cx, cy + 6.8f * s);
                break;

            case ToolbarButtonId.Ocr:
                // Viewfinder corners + '文'
                float b = 7.2f * s;
                float cLen = 3.2f * s;
                g.DrawLines(pen, [new PointF(cx - b, cy - b + cLen), new PointF(cx - b, cy - b), new PointF(cx - b + cLen, cy - b)]);
                g.DrawLines(pen, [new PointF(cx + b - cLen, cy - b), new PointF(cx + b, cy - b), new PointF(cx + b, cy - b + cLen)]);
                g.DrawLines(pen, [new PointF(cx + b, cy + b - cLen), new PointF(cx + b, cy + b), new PointF(cx + b - cLen, cy + b)]);
                g.DrawLines(pen, [new PointF(cx - b + cLen, cy + b), new PointF(cx - b, cy + b), new PointF(cx - b, cy + b - cLen)]);
                using (var ocrFont = new Font("Microsoft YaHei UI", 9.5f * s, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString("文", ocrFont, brush, new RectangleF(cx - 7 * s, cy - 7 * s, 14 * s, 14 * s), sf);
                }
                break;

            case ToolbarButtonId.Scroll:
                // Scroll down document icon
                g.DrawRectangle(pen, cx - 5.5f * s, cy - 6.8f * s, 11 * s, 9 * s);
                g.DrawLine(pen, cx, cy + 3.5f * s, cx, cy + 7.2f * s);
                g.DrawLine(pen, cx - 3 * s, cy + 5 * s, cx, cy + 7.5f * s);
                g.DrawLine(pen, cx + 3 * s, cy + 5 * s, cx, cy + 7.5f * s);
                break;

            case ToolbarButtonId.Save:
                g.DrawLine(pen, cx, cy - 6 * s, cx, cy + 2.5f * s);
                g.DrawLine(pen, cx - 3.5f * s, cy - 1 * s, cx, cy + 2.5f * s);
                g.DrawLine(pen, cx + 3.5f * s, cy - 1 * s, cx, cy + 2.5f * s);
                g.DrawLine(pen, cx - 5.5f * s, cy + 6 * s, cx + 5.5f * s, cy + 6 * s);
                break;

            case ToolbarButtonId.Cancel:
                g.DrawLine(pen, cx - 5 * s, cy - 5 * s, cx + 5 * s, cy + 5 * s);
                g.DrawLine(pen, cx + 5 * s, cy - 5 * s, cx - 5 * s, cy + 5 * s);
                break;

            case ToolbarButtonId.Confirm:
                g.DrawLine(pen, cx - 6 * s, cy + 0.5f * s, cx - 1.5f * s, cy + 5 * s);
                g.DrawLine(pen, cx - 1.5f * s, cy + 5 * s, cx + 6.5f * s, cy - 4.5f * s);
                break;
        }
    }

    private bool IsToolButtonActive(ToolbarButtonId id) => id switch
    {
        ToolbarButtonId.Rect => _activeTool == AnnotationTool.Rect,
        ToolbarButtonId.Ellipse => _activeTool == AnnotationTool.Ellipse,
        ToolbarButtonId.Arrow => _activeTool == AnnotationTool.Arrow,
        ToolbarButtonId.Brush => _activeTool == AnnotationTool.Brush,
        ToolbarButtonId.Highlighter => _activeTool == AnnotationTool.Highlighter,
        ToolbarButtonId.Mosaic => _activeTool == AnnotationTool.Mosaic,
        ToolbarButtonId.Text => _activeTool == AnnotationTool.Text,
        ToolbarButtonId.StepNumber => _activeTool == AnnotationTool.StepNumber,
        _ => false
    };

    private bool IsButtonEnabled(ToolbarButtonId id) => id switch
    {
        ToolbarButtonId.Undo => _annotations.Count > 0,
        ToolbarButtonId.Redo => _redoStack.Count > 0,
        _ => true
    };

    private float GetCurrentStrokeWidth()
    {
        float basePx = _strokeSizeIndex switch
        {
            0 => 2.2f,
            2 => 6.0f,
            _ => 3.8f
        };
        return basePx * _dpiScale;
    }

    private float GetCurrentFontSizePx()
    {
        float basePx = _strokeSizeIndex switch
        {
            0 => 15f,
            2 => 27f,
            _ => 20f
        };
        return basePx * _dpiScale;
    }

    private float GetCurrentStepRadius()
    {
        float basePx = _strokeSizeIndex switch
        {
            0 => 11f,
            2 => 17f,
            _ => 14f
        };
        return basePx * _dpiScale;
    }

    private int GetNextStepNumber()
    {
        int maxNum = 0;
        foreach (AnnotationItem item in _annotations)
        {
            if (item is StepNumberAnnotation s && s.Number > maxNum)
            {
                maxNum = s.Number;
            }
        }
        return maxNum + 1;
    }

    private void CommitInlineTextIfOpen()
    {
        if (_inlineTextBox is null) return;

        string text = _inlineTextBox.Text.TrimEnd('\r', '\n');
        TextBox box = _inlineTextBox;
        _inlineTextBox = null;
        Controls.Remove(box);
        box.Dispose();

        if (!string.IsNullOrWhiteSpace(text))
        {
            _annotations.Add(new TextAnnotation
            {
                Location = _inlineTextOrigin,
                Text = text,
                Color = _activeColor,
                FontSizePx = GetCurrentFontSizePx()
            });
            _redoStack.Clear();
        }

        Focus();
        Invalidate();
    }

    private void CancelInlineText()
    {
        if (_inlineTextBox is null) return;
        TextBox box = _inlineTextBox;
        _inlineTextBox = null;
        Controls.Remove(box);
        box.Dispose();
        Focus();
        Invalidate();
    }

    private void OpenInlineTextBox(Point location)
    {
        CommitInlineTextIfOpen();

        _inlineTextOrigin = location;
        float fontSize = GetCurrentFontSizePx();
        int maxW = Math.Max((int)Math.Round(120 * _dpiScale), _selection.Right - location.X - 6);
        int initW = Math.Min(maxW, (int)Math.Round(200 * _dpiScale));
        int initH = Math.Max((int)Math.Round(fontSize * 1.65f), (int)Math.Round(30 * _dpiScale));

        var tb = new TextBox
        {
            Multiline = true,
            BorderStyle = BorderStyle.FixedSingle,
            Location = location,
            Size = new Size(initW, initH),
            Font = new Font("Microsoft YaHei UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel),
            ForeColor = _activeColor,
            BackColor = _activeColor.GetBrightness() > 0.65f ? Color.FromArgb(32, 32, 36) : Color.FromArgb(248, 248, 250),
            AcceptsReturn = true,
            WordWrap = false
        };

        tb.TextChanged += (_, _) =>
        {
            if (tb.IsDisposed) return;
            Size measured = TextRenderer.MeasureText(tb.Text + "   ", tb.Font, new Size(maxW, 0), TextFormatFlags.TextBoxControl);
            int targetW = Math.Clamp(measured.Width + (int)Math.Round(24 * _dpiScale), initW, maxW);
            int maxH = Math.Max(initH, _selection.Bottom - location.Y - 6);
            int targetH = Math.Clamp(measured.Height + (int)Math.Round(14 * _dpiScale), initH, maxH);
            tb.Size = new Size(targetW, targetH);
        };

        tb.KeyDown += (_, ke) =>
        {
            if (ke.KeyCode == Keys.Escape)
            {
                ke.Handled = true;
                ke.SuppressKeyPress = true;
                CancelInlineText();
            }
            else if (ke.Control && ke.KeyCode == Keys.Enter)
            {
                ke.Handled = true;
                ke.SuppressKeyPress = true;
                CommitInlineTextIfOpen();
            }
        };

        _inlineTextBox = tb;
        Controls.Add(tb);
        tb.BringToFront();
        tb.Focus();
    }

    private void SelectTool(AnnotationTool tool)
    {
        CommitInlineTextIfOpen();
        _activeTool = _activeTool == tool ? AnnotationTool.None : tool;
        if (_activeTool == AnnotationTool.Mosaic && _mosaicCache is null)
        {
            _mosaicCache = new MosaicSurfaceCache(CropRawRect);
        }
        UpdateToolbarBounds();
        Invalidate();
    }

    private void UndoAnnotation()
    {
        CommitInlineTextIfOpen();
        if (_annotations.Count == 0) return;
        AnnotationItem last = _annotations[^1];
        _annotations.RemoveAt(_annotations.Count - 1);
        _redoStack.Push(last);
        Invalidate();
    }

    private void RedoAnnotation()
    {
        CommitInlineTextIfOpen();
        if (_redoStack.Count == 0) return;
        _annotations.Add(_redoStack.Pop());
        Invalidate();
    }

    private void ExecuteToolbarButton(ToolbarButtonId id)
    {
        switch (id)
        {
            case ToolbarButtonId.Rect: SelectTool(AnnotationTool.Rect); break;
            case ToolbarButtonId.Ellipse: SelectTool(AnnotationTool.Ellipse); break;
            case ToolbarButtonId.Arrow: SelectTool(AnnotationTool.Arrow); break;
            case ToolbarButtonId.Brush: SelectTool(AnnotationTool.Brush); break;
            case ToolbarButtonId.Highlighter: SelectTool(AnnotationTool.Highlighter); break;
            case ToolbarButtonId.Mosaic: SelectTool(AnnotationTool.Mosaic); break;
            case ToolbarButtonId.Text: SelectTool(AnnotationTool.Text); break;
            case ToolbarButtonId.StepNumber: SelectTool(AnnotationTool.StepNumber); break;
            case ToolbarButtonId.Undo: UndoAnnotation(); break;
            case ToolbarButtonId.Redo: RedoAnnotation(); break;
            case ToolbarButtonId.Pin: PinSelectionAndClose(); break;
            case ToolbarButtonId.Ocr: OcrSelectionAndClose(); break;
            case ToolbarButtonId.Scroll: StartScrollCaptureAndClose(); break;
            case ToolbarButtonId.Save: SaveSelectionToFile(); break;
            case ToolbarButtonId.Cancel: Close(); break;
            case ToolbarButtonId.Confirm: CopySelectionToClipboardAndClose(); break;
        }
    }

    private ToolbarButtonId HitTestToolbar(Point pt)
    {
        if (_state is not (CaptureState.Selected or CaptureState.Drawing) || _toolbarRect.IsEmpty || !_toolbarRect.Contains(pt))
        {
            return ToolbarButtonId.None;
        }

        foreach (var kv in _buttonRects)
        {
            if (kv.Value.Contains(pt)) return kv.Key;
        }
        return ToolbarButtonId.None;
    }

    private int HitTestSubToolbar(Point pt)
    {
        if (_subBarRect.IsEmpty || !_subBarRect.Contains(pt)) return -1;

        for (int i = 0; i < 3; i++)
        {
            if (_sizeDotRects[i].Contains(pt)) return i;
        }

        if (_activeTool == AnnotationTool.Mosaic)
        {
            if (_mosaicPixelBtnRect.Contains(pt)) return 20;
            if (_mosaicBlurBtnRect.Contains(pt)) return 21;
        }
        else
        {
            for (int i = 0; i < PaletteColors.Length; i++)
            {
                if (_colorSwatchRects[i].Contains(pt)) return 10 + i;
            }
        }
        return -1;
    }

    private void ApplySubToolbarHit(int hit)
    {
        if (hit is >= 0 and <= 2)
        {
            _strokeSizeIndex = hit;
            _settings.StrokeSizeIndex = hit;
            _settings.Save();
            if (_inlineTextBox is not null)
            {
                _inlineTextBox.Font = new Font("Microsoft YaHei UI", GetCurrentFontSizePx(), FontStyle.Bold, GraphicsUnit.Pixel);
            }
            Invalidate(_subBarRect);
        }
        else if (hit is >= 10 and <= 15)
        {
            int idx = hit - 10;
            _activeColor = PaletteColors[idx];
            _settings.AnnotationColorArgb = _activeColor.ToArgb();
            _settings.Save();
            if (_inlineTextBox is not null)
            {
                _inlineTextBox.ForeColor = _activeColor;
                _inlineTextBox.BackColor = _activeColor.GetBrightness() > 0.65f ? Color.FromArgb(32, 32, 36) : Color.FromArgb(248, 248, 250);
            }
            Invalidate(_subBarRect);
        }
        else if (hit == 20)
        {
            _mosaicStyle = MosaicStyle.Pixelate;
            _settings.MosaicStyleIndex = 0;
            _settings.Save();
            Invalidate(_subBarRect);
        }
        else if (hit == 21)
        {
            _mosaicStyle = MosaicStyle.Blur;
            _settings.MosaicStyleIndex = 1;
            _settings.Save();
            Invalidate(_subBarRect);
        }
    }

    private void InvalidateMagnifierDirty(Point newMousePos)
    {
        if (!_lastMagnifierRect.IsEmpty)
        {
            Invalidate(Rectangle.Inflate(_lastMagnifierRect, 2, 2));
        }
        ComputeMagnifierLayout(newMousePos, out Rectangle nextMag, out _, out _, out _, out _);
        Invalidate(Rectangle.Inflate(nextMag, 2, 2));
    }

    private void InvalidateSelectionChange(Rectangle oldSel, Rectangle newSel, Point newMousePos)
    {
        InvalidateMagnifierDirty(newMousePos);

        if (!_lastBadgeRect.IsEmpty)
        {
            Invalidate(Rectangle.Inflate(_lastBadgeRect, 3, 3));
        }
        if (newSel.Width > 0 && newSel.Height > 0)
        {
            Rectangle nextBadge = ComputeDimensionBadgeRect(newSel, out _);
            Invalidate(Rectangle.Inflate(nextBadge, 3, 3));
        }

        int pad = (int)Math.Ceiling(_borderThickness) + _handleDrawSize + 4;
        if (oldSel.IsEmpty && newSel.IsEmpty) return;
        if (oldSel.IsEmpty)
        {
            Invalidate(Rectangle.Inflate(newSel, pad, pad));
            return;
        }
        if (newSel.IsEmpty)
        {
            Invalidate(Rectangle.Inflate(oldSel, pad, pad));
            return;
        }

        Invalidate(Rectangle.Inflate(Rectangle.Union(oldSel, newSel), pad, pad));
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);

        if (e.Button == MouseButtons.Right)
        {
            if (_inlineTextBox is not null)
            {
                CancelInlineText();
                return;
            }
            if (_state == CaptureState.Selected)
            {
                if (_activeTool != AnnotationTool.None)
                {
                    _activeTool = AnnotationTool.None;
                    UpdateToolbarBounds();
                    Invalidate();
                }
                else
                {
                    // Return to QQ/WeChat smart window hover mode on first right-click; close on second.
                    _selection = Rectangle.Empty;
                    _annotations.Clear();
                    _redoStack.Clear();
                    _state = CaptureState.Hovering;
                    _hoveredButton = ToolbarButtonId.None;
                    _hoverCandidate = _windowDetector?.HitTest(e.Location, _topLevelSnapOnly, out _hoverIsSubElement) ?? Rectangle.Empty;
                    Cursor = Cursors.Cross;
                    Invalidate();
                }
            }
            else
            {
                Close();
            }
            return;
        }

        if (e.Button != MouseButtons.Left) return;

        if (_state == CaptureState.Hovering)
        {
            _dragStart = e.Location;
            _pendingDragFromHover = true;
            return;
        }

        if (_state == CaptureState.Selected)
        {
            // Check toolbar & sub-toolbar first.
            ToolbarButtonId hitBtn = HitTestToolbar(e.Location);
            if (hitBtn != ToolbarButtonId.None)
            {
                if (IsButtonEnabled(hitBtn))
                {
                    ExecuteToolbarButton(hitBtn);
                }
                return;
            }

            int subHit = HitTestSubToolbar(e.Location);
            if (subHit >= 0)
            {
                ApplySubToolbarHit(subHit);
                return;
            }

            // Clicking outside text box commits active inline text.
            if (_inlineTextBox is not null)
            {
                CommitInlineTextIfOpen();
                if (_activeTool == AnnotationTool.Text && _selection.Contains(e.Location))
                {
                    OpenInlineTextBox(e.Location);
                }
                return;
            }

            // Resize handles always remain interactive even with a drawing tool selected.
            ResizeHandle handle = HitTestHandle(_selection, e.Location);
            if (handle != ResizeHandle.None)
            {
                _state = CaptureState.Resizing;
                _activeHandle = handle;
                _dragStart = e.Location;
                _initialSelection = _selection;
                Invalidate();
                return;
            }

            // If an annotation tool is active and user clicks inside selection: draw!
            if (_activeTool != AnnotationTool.None && _selection.Contains(e.Location))
            {
                BeginAnnotation(e.Location);
                return;
            }

            // Otherwise, dragging inside selection moves it; clicking outside starts a new selection (when no annotations yet).
            if (_selection.Contains(e.Location))
            {
                _state = CaptureState.Moving;
                _dragStart = e.Location;
                _initialSelection = _selection;
                Cursor = Cursors.SizeAll;
                return;
            }

            if (_annotations.Count == 0 && _activeTool == AnnotationTool.None)
            {
                _state = CaptureState.Selecting;
                _dragStart = e.Location;
                _selection = new Rectangle(e.Location, Size.Empty);
                Invalidate();
            }
        }
    }

    private void BeginAnnotation(Point pt)
    {
        if (_activeTool == AnnotationTool.Text)
        {
            OpenInlineTextBox(pt);
            return;
        }

        if (_activeTool == AnnotationTool.StepNumber)
        {
            _annotations.Add(new StepNumberAnnotation
            {
                Center = pt,
                Number = GetNextStepNumber(),
                Color = _activeColor,
                Radius = GetCurrentStepRadius()
            });
            _redoStack.Clear();
            Invalidate(_selection);
            Invalidate(_toolbarRect);
            return;
        }

        _dragStart = pt;
        _state = CaptureState.Drawing;
        float sw = GetCurrentStrokeWidth();

        _inProgressAnnotation = _activeTool switch
        {
            AnnotationTool.Rect => new RectAnnotation { Bounds = new Rectangle(pt, Size.Empty), Color = _activeColor, StrokeWidth = sw },
            AnnotationTool.Ellipse => new EllipseAnnotation { Bounds = new Rectangle(pt, Size.Empty), Color = _activeColor, StrokeWidth = sw },
            AnnotationTool.Arrow => new ArrowAnnotation { Start = pt, End = pt, Color = _activeColor, StrokeWidth = sw },
            AnnotationTool.Brush => CreateBrushItem(pt, sw),
            AnnotationTool.Highlighter => CreateHighlighterItem(pt, sw),
            AnnotationTool.Mosaic => CreateMosaicItem(pt, sw),
            _ => null
        };

        if (_inProgressAnnotation is null)
        {
            _state = CaptureState.Selected;
        }
        else
        {
            Invalidate(_selection);
        }
    }

    private BrushAnnotation CreateBrushItem(Point pt, float sw)
    {
        var item = new BrushAnnotation { Color = _activeColor, StrokeWidth = sw };
        item.Points.Add(pt);
        return item;
    }

    private HighlighterAnnotation CreateHighlighterItem(Point pt, float sw)
    {
        var item = new HighlighterAnnotation { Color = _activeColor, StrokeWidth = sw };
        item.Points.Add(pt);
        return item;
    }

    private MosaicAnnotation CreateMosaicItem(Point pt, float sw)
    {
        _mosaicCache ??= new MosaicSurfaceCache(CropRawRect);
        var item = new MosaicAnnotation { Style = _mosaicStyle, StrokeWidth = sw };
        item.Points.Add(pt);
        return item;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _mousePos = e.Location;
        _hasMousePos = true;

        if (_pendingDragFromHover)
        {
            int threshold = Math.Max(4, (int)Math.Round(4 * _dpiScale));
            if (Math.Abs(e.X - _dragStart.X) >= threshold || Math.Abs(e.Y - _dragStart.Y) >= threshold)
            {
                _pendingDragFromHover = false;
                _state = CaptureState.Selecting;
                Rectangle oldHover = _hoverCandidate;
                _hoverCandidate = Rectangle.Empty;
                _selection = NormalizeRect(_dragStart, ClampToClient(e.Location));
                InvalidateSelectionChange(oldHover, _selection, e.Location);
            }
            return;
        }

        switch (_state)
        {
            case CaptureState.Hovering:
            {
                Cursor = Cursors.Cross;
                Rectangle oldCandidate = _hoverCandidate;
                if (_windowDetector is not null)
                {
                    _hoverCandidate = _windowDetector.HitTest(e.Location, _topLevelSnapOnly, out _hoverIsSubElement);
                }
                if (_hoverCandidate != oldCandidate)
                {
                    InvalidateSelectionChange(oldCandidate, _hoverCandidate, e.Location);
                }
                else
                {
                    InvalidateMagnifierDirty(e.Location);
                }
                break;
            }

            case CaptureState.Selecting:
            {
                Rectangle oldSel = _selection;
                _selection = NormalizeRect(_dragStart, ClampToClient(e.Location));
                InvalidateSelectionChange(oldSel, _selection, e.Location);
                break;
            }

            case CaptureState.Moving:
            {
                Rectangle oldSel = _selection;
                int dx = e.X - _dragStart.X;
                int dy = e.Y - _dragStart.Y;
                int newX = Math.Clamp(_initialSelection.X + dx, 0, Math.Max(0, ClientSize.Width - _initialSelection.Width));
                int newY = Math.Clamp(_initialSelection.Y + dy, 0, Math.Max(0, ClientSize.Height - _initialSelection.Height));
                _selection = new Rectangle(newX, newY, _initialSelection.Width, _initialSelection.Height);
                InvalidateSelectionChange(oldSel, _selection, e.Location);
                break;
            }

            case CaptureState.Resizing:
            {
                Rectangle oldSel = _selection;
                _selection = ResizeSelection(_initialSelection, _activeHandle, ClampToClient(e.Location));
                InvalidateSelectionChange(oldSel, _selection, e.Location);
                break;
            }

            case CaptureState.Drawing:
            {
                Point clamped = ClampToSelection(e.Location);
                bool shift = (ModifierKeys & Keys.Shift) != 0;
                UpdateInProgressAnnotation(clamped, shift);
                Invalidate(_selection);
                break;
            }

            case CaptureState.Selected:
            {
                ToolbarButtonId hoveredBtn = HitTestToolbar(e.Location);
                int hoveredSub = HitTestSubToolbar(e.Location);
                bool toolbarChanged = hoveredBtn != _hoveredButton;
                bool subChanged = hoveredSub != _hoveredSubIndex;
                _hoveredButton = hoveredBtn;
                _hoveredSubIndex = hoveredSub;

                if (toolbarChanged)
                {
                    // Invalidate toolbar + tooltip area above/below it.
                    Invalidate(Rectangle.Inflate(_toolbarRect, 36, (int)Math.Round(34 * _dpiScale)));
                }
                if (subChanged && !_subBarRect.IsEmpty)
                {
                    Invalidate(_subBarRect);
                }

                if (hoveredBtn != ToolbarButtonId.None || hoveredSub >= 0)
                {
                    Cursor = Cursors.Hand;
                }
                else
                {
                    ResizeHandle handle = HitTestHandle(_selection, e.Location);
                    if (handle != ResizeHandle.None)
                    {
                        Cursor = GetCursorForHandle(handle);
                    }
                    else if (_selection.Contains(e.Location))
                    {
                        Cursor = _activeTool switch
                        {
                            AnnotationTool.None => Cursors.SizeAll,
                            AnnotationTool.Text => Cursors.IBeam,
                            _ => Cursors.Cross
                        };
                    }
                    else
                    {
                        Cursor = Cursors.Cross;
                    }
                }
                break;
            }
        }
    }

    private void UpdateInProgressAnnotation(Point current, bool constrainSquareOrAxis)
    {
        switch (_inProgressAnnotation)
        {
            case RectAnnotation rect:
                rect.Bounds = constrainSquareOrAxis
                    ? NormalizeSquare(_dragStart, current)
                    : NormalizeRect(_dragStart, current);
                break;

            case EllipseAnnotation ellipse:
                ellipse.Bounds = constrainSquareOrAxis
                    ? NormalizeSquare(_dragStart, current)
                    : NormalizeRect(_dragStart, current);
                break;

            case ArrowAnnotation arrow:
                arrow.End = current;
                break;

            case BrushAnnotation brush:
                if (brush.Points.Count == 0 || DistanceSquared(brush.Points[^1], current) >= 4)
                {
                    brush.Points.Add(current);
                }
                break;

            case HighlighterAnnotation hl:
                if (constrainSquareOrAxis)
                {
                    // Shift-straight highlighter: snap strictly horizontal or vertical from drag start!
                    Point constrained = Math.Abs(current.X - _dragStart.X) >= Math.Abs(current.Y - _dragStart.Y)
                        ? new Point(current.X, _dragStart.Y)
                        : new Point(_dragStart.X, current.Y);
                    if (hl.Points.Count == 1) hl.Points.Add(constrained);
                    else hl.Points[1] = constrained;
                }
                else if (hl.Points.Count == 0 || DistanceSquared(hl.Points[^1], current) >= 6)
                {
                    hl.Points.Add(current);
                }
                break;

            case MosaicAnnotation mosaic:
                if (mosaic.Points.Count == 0 || DistanceSquared(mosaic.Points[^1], current) >= 9)
                {
                    mosaic.Points.Add(current);
                }
                break;
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;

        if (_pendingDragFromHover)
        {
            _pendingDragFromHover = false;
            if (_hoverCandidate.Width >= 4 && _hoverCandidate.Height >= 4)
            {
                _selection = _hoverCandidate;
                _hoverCandidate = Rectangle.Empty;
                _state = CaptureState.Selected;
                UpdateToolbarBounds();
                Invalidate();
            }
            return;
        }

        if (_state == CaptureState.Selecting)
        {
            if (_selection.Width < 4 || _selection.Height < 4)
            {
                _selection = Rectangle.Empty;
                _state = CaptureState.Hovering;
                _hoverCandidate = _windowDetector?.HitTest(e.Location, _topLevelSnapOnly, out _hoverIsSubElement) ?? Rectangle.Empty;
            }
            else
            {
                _state = CaptureState.Selected;
                UpdateToolbarBounds();
            }
            Invalidate();
        }
        else if (_state is CaptureState.Moving or CaptureState.Resizing)
        {
            _state = CaptureState.Selected;
            _activeHandle = ResizeHandle.None;
            UpdateToolbarBounds();
            Invalidate();
        }
        else if (_state == CaptureState.Drawing)
        {
            _state = CaptureState.Selected;
            if (_inProgressAnnotation is not null && IsMeaningfulAnnotation(_inProgressAnnotation))
            {
                _annotations.Add(_inProgressAnnotation);
                _redoStack.Clear();
            }
            _inProgressAnnotation = null;
            Invalidate();
        }
    }

    private static bool IsMeaningfulAnnotation(AnnotationItem item) => item switch
    {
        RectAnnotation r => r.Bounds.Width >= 3 && r.Bounds.Height >= 3,
        EllipseAnnotation el => el.Bounds.Width >= 3 && el.Bounds.Height >= 3,
        ArrowAnnotation a => DistanceSquared(a.Start, a.End) >= 25,
        BrushAnnotation b => b.Points.Count >= 1,
        HighlighterAnnotation h => h.Points.Count >= 1,
        MosaicAnnotation m => m.Points.Count >= 1,
        _ => true
    };

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button != MouseButtons.Left) return;

        if (_state == CaptureState.Selected &&
            _activeTool == AnnotationTool.None &&
            _selection.Contains(e.Location) &&
            HitTestToolbar(e.Location) == ToolbarButtonId.None &&
            HitTestSubToolbar(e.Location) < 0)
        {
            CopySelectionToClipboardAndClose();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        // When inline text editor has focus, let it handle normal keys.
        if (_inlineTextBox is not null && _inlineTextBox.Focused)
        {
            return;
        }

        if (e.KeyCode == Keys.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }

        // Toggle HEX / RGB in magnifier via Shift while hovering/selecting
        if (e.KeyCode is Keys.ShiftKey or Keys.LShiftKey or Keys.RShiftKey &&
            _state is CaptureState.Hovering or CaptureState.Selecting or CaptureState.Resizing)
        {
            _showRgbInMagnifier = !_showRgbInMagnifier;
            if (!_lastMagnifierRect.IsEmpty) Invalidate(_lastMagnifierRect);
            return;
        }

        // Copy hovered pixel color with C (exact QQ/WeChat shortcut!)
        if (!e.Control && !e.Alt && e.KeyCode == Keys.C &&
            _state is CaptureState.Hovering or CaptureState.Selecting)
        {
            e.Handled = true;
            CopyPixelColorAndClose();
            return;
        }

        // Tab toggles top-level window vs child element snap while hovering
        if (e.KeyCode == Keys.Tab && _state == CaptureState.Hovering && _windowDetector is not null)
        {
            e.Handled = true;
            _topLevelSnapOnly = !_topLevelSnapOnly;
            Rectangle old = _hoverCandidate;
            _hoverCandidate = _windowDetector.HitTest(_mousePos, _topLevelSnapOnly, out _hoverIsSubElement);
            InvalidateSelectionChange(old, _hoverCandidate, _mousePos);
            return;
        }

        // Ctrl + A: Select full current monitor immediately
        if (e.Control && e.KeyCode == Keys.A)
        {
            e.Handled = true;
            Point targetPt = _hasMousePos ? _mousePos : PointToClient(Cursor.Position);
            Rectangle currentScreen = GetLocalScreenBounds(targetPt);
            if (currentScreen.Width > 0 && currentScreen.Height > 0)
            {
                _hoverCandidate = Rectangle.Empty;
                _selection = currentScreen;
                _state = CaptureState.Selected;
                UpdateToolbarBounds();
                Invalidate();
            }
            return;
        }

        if (_state != CaptureState.Selected || _selection.Width <= 0 || _selection.Height <= 0)
        {
            return;
        }

        // Undo / Redo
        if (e.Control && e.KeyCode == Keys.Z)
        {
            e.Handled = true;
            if (e.Shift) RedoAnnotation();
            else UndoAnnotation();
            return;
        }
        if (e.Control && e.KeyCode == Keys.Y)
        {
            e.Handled = true;
            RedoAnnotation();
            return;
        }

        // Output actions
        if (e.KeyCode is Keys.Enter or Keys.Space || (e.Control && e.KeyCode == Keys.C))
        {
            e.Handled = true;
            CopySelectionToClipboardAndClose();
            return;
        }
        if (e.Control && e.KeyCode == Keys.S)
        {
            e.Handled = true;
            SaveSelectionToFile();
            return;
        }
        if (e.KeyCode == Keys.F3)
        {
            e.Handled = true;
            PinSelectionAndClose();
            return;
        }
        if (e.Control && e.KeyCode == Keys.O)
        {
            e.Handled = true;
            OcrSelectionAndClose();
            return;
        }

        // Single-key tool shortcuts (QQ/WeChat style)
        if (!e.Control && !e.Alt)
        {
            switch (e.KeyCode)
            {
                case Keys.R or Keys.D1: e.Handled = true; SelectTool(AnnotationTool.Rect); return;
                case Keys.O or Keys.D2: e.Handled = true; SelectTool(AnnotationTool.Ellipse); return;
                case Keys.A or Keys.D3: e.Handled = true; SelectTool(AnnotationTool.Arrow); return;
                case Keys.P or Keys.D4: e.Handled = true; SelectTool(AnnotationTool.Brush); return;
                case Keys.H or Keys.D5: e.Handled = true; SelectTool(AnnotationTool.Highlighter); return;
                case Keys.M or Keys.D6: e.Handled = true; SelectTool(AnnotationTool.Mosaic); return;
                case Keys.T or Keys.D7: e.Handled = true; SelectTool(AnnotationTool.Text); return;
                case Keys.N or Keys.D8: e.Handled = true; SelectTool(AnnotationTool.StepNumber); return;
                case Keys.L: e.Handled = true; StartScrollCaptureAndClose(); return;
            }
        }

        // Arrow-key 1px / 10px fine nudging
        int step = e.Shift ? 10 : 1;
        int stepX = e.KeyCode == Keys.Left ? -step : e.KeyCode == Keys.Right ? step : 0;
        int stepY = e.KeyCode == Keys.Up ? -step : e.KeyCode == Keys.Down ? step : 0;
        if (stepX != 0 || stepY != 0)
        {
            e.Handled = true;
            int newX = Math.Clamp(_selection.X + stepX, 0, Math.Max(0, ClientSize.Width - _selection.Width));
            int newY = Math.Clamp(_selection.Y + stepY, 0, Math.Max(0, ClientSize.Height - _selection.Height));
            _selection = new Rectangle(newX, newY, _selection.Width, _selection.Height);
            UpdateToolbarBounds();
            Invalidate();
        }
    }

    private void CopyPixelColorAndClose()
    {
        Color pixel = GetPixelColorAt(_mousePos.X, _mousePos.Y);
        string text = _showRgbInMagnifier
            ? $"rgb({pixel.R}, {pixel.G}, {pixel.B})"
            : $"#{pixel.R:X2}{pixel.G:X2}{pixel.B:X2}";
        try
        {
            Clipboard.SetText(text);
            _notifyInfo?.Invoke($"色值已复制：{text}");
        }
        catch (Exception ex)
        {
            _notifyError?.Invoke($"复制色值失败：{ex.Message}");
        }
        Close();
    }

    private Bitmap CropRawRect(Rectangle localRect)
    {
        var rect = Rectangle.Intersect(localRect, new Rectangle(0, 0, _virtualBounds.Width, _virtualBounds.Height));
        var cropped = new Bitmap(Math.Max(1, rect.Width), Math.Max(1, rect.Height), PixelFormat.Format32bppRgb);
        using (Graphics g = Graphics.FromImage(cropped))
        {
            IntPtr hdc = g.GetHdc();
            try
            {
                BitBlt(hdc, 0, 0, rect.Width, rect.Height, _dcFull, rect.X, rect.Y, Srccopy);
            }
            finally
            {
                g.ReleaseHdc(hdc);
            }
        }
        return cropped;
    }

    private Bitmap ComposeFinalBitmap()
    {
        CommitInlineTextIfOpen();
        var rect = Rectangle.Intersect(_selection, new Rectangle(0, 0, _virtualBounds.Width, _virtualBounds.Height));
        Bitmap finalBmp = CropRawRect(rect);

        if (_annotations.Count > 0)
        {
            using Graphics g = Graphics.FromImage(finalBmp);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(-rect.X, -rect.Y);
            foreach (AnnotationItem item in _annotations)
            {
                item.Render(g, _mosaicCache, rect, _dpiScale);
            }
        }

        return finalBmp;
    }

    private Rectangle SelectionToScreenRect() =>
        new(_selection.X + _virtualBounds.Left, _selection.Y + _virtualBounds.Top, _selection.Width, _selection.Height);

    private void CopySelectionToClipboardAndClose()
    {
        if (_selection.Width <= 0 || _selection.Height <= 0) return;
        try
        {
            using Bitmap finalBmp = ComposeFinalBitmap();
            Clipboard.SetDataObject(finalBmp, copy: true, retryTimes: 10, retryDelay: 50);
            Close();
        }
        catch (Exception ex)
        {
            _notifyError?.Invoke($"复制到剪贴板失败：{ex.Message}");
            Close();
        }
    }

    private void PinSelectionAndClose()
    {
        if (_selection.Width <= 0 || _selection.Height <= 0) return;
        Bitmap bmp = ComposeFinalBitmap();
        Rectangle screenRect = SelectionToScreenRect();
        Close();
        _onPinRequested?.Invoke(bmp, screenRect);
    }

    private void OcrSelectionAndClose()
    {
        if (_selection.Width <= 0 || _selection.Height <= 0) return;
        Bitmap bmp = ComposeFinalBitmap();
        Rectangle screenRect = SelectionToScreenRect();
        Close();
        _onOcrRequested?.Invoke(bmp, screenRect);
    }

    private void StartScrollCaptureAndClose()
    {
        if (_selection.Width < 20 || _selection.Height < 20) return;
        Bitmap initialFrame = CropRawRect(_selection);
        Rectangle screenRect = SelectionToScreenRect();
        Close();
        _onScrollCaptureRequested?.Invoke(initialFrame, screenRect);
    }

    private void SaveSelectionToFile()
    {
        if (_selection.Width <= 0 || _selection.Height <= 0) return;

        using Bitmap cropped = ComposeFinalBitmap();
        Hide();

        using var dialog = new SaveFileDialog
        {
            Title = "保存截图",
            Filter = "PNG 图片 (*.png)|*.png|JPEG 图片 (*.jpg;*.jpeg)|*.jpg;*.jpeg|BMP 位图 (*.bmp)|*.bmp",
            DefaultExt = "png",
            AddExtension = true,
            InitialDirectory = Directory.Exists(_settings.LastSaveDirectory)
                ? _settings.LastSaveDirectory
                : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            FileName = $"QuickShot_{DateTime.Now:yyyyMMdd_HHmmss}.png"
        };

        if (dialog.ShowDialog() == DialogResult.OK)
        {
            string ext = Path.GetExtension(dialog.FileName).ToLowerInvariant();
            ImageFormat format = ext switch
            {
                ".jpg" or ".jpeg" => ImageFormat.Jpeg,
                ".bmp" => ImageFormat.Bmp,
                _ => ImageFormat.Png
            };
            try
            {
                cropped.Save(dialog.FileName, format);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"保存截图失败：{ex.Message}\n\n请检查目标目录写入权限或更换路径重试。",
                    "QuickShot",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                Show();
                Activate();
                Focus();
                return;
            }

            string? dir = Path.GetDirectoryName(dialog.FileName);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                _settings.LastSaveDirectory = dir;
                _settings.Save();
            }

            _notifySaved?.Invoke(dialog.FileName);
            Close();
        }
        else
        {
            Show();
            Activate();
            Focus();
        }
    }

    private Point ClampToClient(Point pt) =>
        new(Math.Clamp(pt.X, 0, ClientSize.Width), Math.Clamp(pt.Y, 0, ClientSize.Height));

    private Point ClampToSelection(Point pt) =>
        new(Math.Clamp(pt.X, _selection.Left, _selection.Right), Math.Clamp(pt.Y, _selection.Top, _selection.Bottom));

    private Rectangle GetLocalScreenBounds(Point clientPoint)
    {
        Point screenPt = new(clientPoint.X + _virtualBounds.Left, clientPoint.Y + _virtualBounds.Top);
        Rectangle screen = Screen.FromPoint(screenPt).Bounds;
        return new Rectangle(
            screen.Left - _virtualBounds.Left,
            screen.Top - _virtualBounds.Top,
            screen.Width,
            screen.Height);
    }

    private static Rectangle NormalizeRect(Point p1, Point p2) =>
        new(Math.Min(p1.X, p2.X), Math.Min(p1.Y, p2.Y), Math.Abs(p1.X - p2.X), Math.Abs(p1.Y - p2.Y));

    private static Rectangle NormalizeSquare(Point anchor, Point current)
    {
        int dx = current.X - anchor.X;
        int dy = current.Y - anchor.Y;
        int side = Math.Max(Math.Abs(dx), Math.Abs(dy));
        int x2 = anchor.X + (dx >= 0 ? side : -side);
        int y2 = anchor.Y + (dy >= 0 ? side : -side);
        return NormalizeRect(anchor, new Point(x2, y2));
    }

    private static int DistanceSquared(Point a, Point b)
    {
        int dx = a.X - b.X;
        int dy = a.Y - b.Y;
        return dx * dx + dy * dy;
    }

    private static Point[] GetHandleCenters(Rectangle sel)
    {
        int midX = sel.Left + sel.Width / 2;
        int midY = sel.Top + sel.Height / 2;
        return
        [
            new Point(sel.Left, sel.Top),
            new Point(midX, sel.Top),
            new Point(sel.Right, sel.Top),
            new Point(sel.Right, midY),
            new Point(sel.Right, sel.Bottom),
            new Point(midX, sel.Bottom),
            new Point(sel.Left, sel.Bottom),
            new Point(sel.Left, midY)
        ];
    }

    private ResizeHandle HitTestHandle(Rectangle sel, Point pt)
    {
        if (sel.IsEmpty) return ResizeHandle.None;
        ResizeHandle[] handles =
        [
            ResizeHandle.TopLeft,
            ResizeHandle.Top,
            ResizeHandle.TopRight,
            ResizeHandle.Right,
            ResizeHandle.BottomRight,
            ResizeHandle.Bottom,
            ResizeHandle.BottomLeft,
            ResizeHandle.Left
        ];
        Point[] centers = GetHandleCenters(sel);
        for (int i = 0; i < centers.Length; i++)
        {
            var hitRect = new Rectangle(
                centers[i].X - _handleHitSize / 2,
                centers[i].Y - _handleHitSize / 2,
                _handleHitSize,
                _handleHitSize);
            if (hitRect.Contains(pt)) return handles[i];
        }
        return ResizeHandle.None;
    }

    private static Cursor GetCursorForHandle(ResizeHandle handle) => handle switch
    {
        ResizeHandle.TopLeft or ResizeHandle.BottomRight => Cursors.SizeNWSE,
        ResizeHandle.TopRight or ResizeHandle.BottomLeft => Cursors.SizeNESW,
        ResizeHandle.Top or ResizeHandle.Bottom => Cursors.SizeNS,
        ResizeHandle.Left or ResizeHandle.Right => Cursors.SizeWE,
        _ => Cursors.Cross
    };

    private static Rectangle ResizeSelection(Rectangle init, ResizeHandle handle, Point current)
    {
        int left = init.Left, top = init.Top, right = init.Right, bottom = init.Bottom;
        switch (handle)
        {
            case ResizeHandle.TopLeft: left = current.X; top = current.Y; break;
            case ResizeHandle.Top: top = current.Y; break;
            case ResizeHandle.TopRight: right = current.X; top = current.Y; break;
            case ResizeHandle.Right: right = current.X; break;
            case ResizeHandle.BottomRight: right = current.X; bottom = current.Y; break;
            case ResizeHandle.Bottom: bottom = current.Y; break;
            case ResizeHandle.BottomLeft: left = current.X; bottom = current.Y; break;
            case ResizeHandle.Left: left = current.X; break;
        }
        int x1 = Math.Min(left, right);
        int y1 = Math.Min(top, bottom);
        int x2 = Math.Max(left, right);
        int y2 = Math.Max(top, bottom);
        return new Rectangle(x1, y1, Math.Max(4, x2 - x1), Math.Max(4, y2 - y1));
    }

    private static GraphicsPath CreateRoundedRectPath(Rectangle rect, int radius)
    {
        int r = Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2);
        int d = Math.Max(1, r * 2);
        var path = new GraphicsPath();
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static void ReleaseGdiPair(IntPtr dc, IntPtr bmp, IntPtr oldBmp)
    {
        if (dc != IntPtr.Zero)
        {
            if (oldBmp != IntPtr.Zero) SelectObject(dc, oldBmp);
            if (bmp != IntPtr.Zero) DeleteObject(bmp);
            DeleteDC(dc);
        }
        else if (bmp != IntPtr.Zero)
        {
            DeleteObject(bmp);
        }
    }

    protected override void Dispose(bool disposing)
    {
        _windowDetector?.CancelBackgroundScan();

        if (!_gdiDisposed)
        {
            _gdiDisposed = true;
            ReleaseGdiPair(_dcBack, _bmpBack, _oldBack);
            ReleaseGdiPair(_dcDimmed, _bmpDimmed, _oldDimmed);
            ReleaseGdiPair(_dcFull, _bmpFull, _oldFull);
        }

        if (disposing)
        {
            _mosaicCache?.Dispose();
            _inlineTextBox?.Dispose();
            _uiFont?.Dispose();
            _smallMonoFont?.Dispose();
            _hintFont?.Dispose();
            _borderPen?.Dispose();
            _snapBorderPen?.Dispose();
            _magnifierCrossPen?.Dispose();
            _handleFillBrush.Dispose();
            _handleOutlinePen.Dispose();
            _badgeBgBrush.Dispose();
            _magnifierBgBrush.Dispose();
            _magnifierBorderPen.Dispose();
            _swatchBorderPen.Dispose();
            _toolbarBgBrush.Dispose();
            _toolbarBorderPen.Dispose();
            _dividerBrush.Dispose();
            _hoverBtnBrush.Dispose();
            _activeBtnBrush.Dispose();
            _hoverCancelBrush.Dispose();
            _hoverConfirmBrush.Dispose();
        }
        base.Dispose(disposing);
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int cx, int cy);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr ho);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(IntPtr hdc, int x, int y, int cx, int cy, IntPtr hdcSrc, int x1, int y1, uint rop);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PatBlt(IntPtr hdc, int x, int y, int w, int h, uint rop);

    [DllImport("gdi32.dll")]
    private static extern int SetStretchBltMode(IntPtr hdc, int mode);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StretchBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest, IntPtr hdcSrc, int xSrc, int ySrc, int wSrc, int hSrc, uint rop);

    [DllImport("gdi32.dll")]
    private static extern uint GetPixel(IntPtr hdc, int x, int y);

    [DllImport("msimg32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AlphaBlend(IntPtr hdcDest, int xoriginDest, int yoriginDest, int wDest, int hDest, IntPtr hdcSrc, int xoriginSrc, int yoriginSrc, int wSrc, int hSrc, BlendFunction ftn);
}
