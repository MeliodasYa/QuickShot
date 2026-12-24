using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace QuickShot;

public sealed class OverlayForm : Form
{
    private enum CaptureState
    {
        Idle,
        Selecting,
        Selected,
        Moving,
        Resizing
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

    private enum ToolbarAction
    {
        None,
        Save,
        Cancel,
        Confirm
    }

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

    private static readonly Color WeChatGreen = Color.FromArgb(7, 193, 96);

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
    private readonly Action<string>? _notifySaved;
    private readonly Action<string>? _notifyError;

    // DPI-scaled UI metrics
    private float _dpiScale = 1f;
    private int _handleDrawSize = 6;
    private int _handleHitSize = 14;
    private const int MagnifierSampleSize = 19;
    private int _magnifierZoom = 6;
    private int _magnifierBoxSize = MagnifierSampleSize * 6;
    private int _magnifierInfoHeight = 46;
    private int _toolbarHeight = 36;
    private int _toolbarButtonWidth = 68;
    private int _toolbarPadding = 6;
    private float _borderThickness = 2f;

    private Font _uiFont = null!;
    private Font _smallMonoFont = null!;
    private Pen _borderPen = null!;
    private Pen _saveIconPen = null!;
    private Pen _cancelIconPen = null!;
    private Pen _confirmIconPen = null!;
    private Pen _magnifierCrossPen = null!;

    private readonly SolidBrush _handleFillBrush = new(WeChatGreen);
    private readonly Pen _handleOutlinePen = new(Color.White, 1f);
    private readonly SolidBrush _badgeBgBrush = new(Color.FromArgb(215, 24, 24, 24));
    private readonly SolidBrush _magnifierBgBrush = new(Color.FromArgb(238, 28, 28, 30));
    private readonly Pen _magnifierBorderPen = new(Color.FromArgb(220, 95, 95, 100), 1f);
    private readonly Pen _swatchBorderPen = new(Color.FromArgb(180, Color.White), 1f);
    private readonly SolidBrush _toolbarBgBrush = new(Color.FromArgb(242, 34, 34, 36));
    private readonly Pen _toolbarBorderPen = new(Color.FromArgb(90, 255, 255, 255), 1f);
    private readonly SolidBrush _hoverSaveBrush = new(Color.FromArgb(62, 62, 68));
    private readonly SolidBrush _hoverCancelBrush = new(Color.FromArgb(68, 52, 52));
    private readonly SolidBrush _hoverConfirmBrush = new(Color.FromArgb(46, 82, 62));

    private CaptureState _state = CaptureState.Idle;
    private Rectangle _selection = Rectangle.Empty;
    private bool _isFullScreenSelection;
    private bool _pendingReselectFromFullScreen;
    private Point _dragStart;
    private Rectangle _initialSelection;
    private ResizeHandle _activeHandle = ResizeHandle.None;
    private Point _mousePos;
    private bool _hasMousePos;

    private Rectangle _toolbarRect = Rectangle.Empty;
    private Rectangle _btnSaveRect = Rectangle.Empty;
    private Rectangle _btnCancelRect = Rectangle.Empty;
    private Rectangle _btnConfirmRect = Rectangle.Empty;
    private ToolbarAction _hoveredAction = ToolbarAction.None;

    private Rectangle _lastMagnifierRect = Rectangle.Empty;
    private Rectangle _lastBadgeRect = Rectangle.Empty;
    private bool _gdiDisposed;

    private OverlayForm(
        IntPtr dcFull, IntPtr bmpFull, IntPtr oldFull,
        IntPtr dcDimmed, IntPtr bmpDimmed, IntPtr oldDimmed,
        IntPtr dcBack, IntPtr bmpBack, IntPtr oldBack,
        Rectangle virtualBounds,
        AppSettings settings,
        Action<string>? notifySaved,
        Action<string>? notifyError)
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
        _notifySaved = notifySaved;
        _notifyError = notifyError;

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
        Action<string>? notifyError = null)
    {
        Rectangle virtualBounds = SystemInformation.VirtualScreen;
        int w = Math.Max(1, virtualBounds.Width);
        int h = Math.Max(1, virtualBounds.Height);

        IntPtr screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
        {
            throw new InvalidOperationException("Failed to acquire desktop DC.");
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

            // Pre-bake dimmed desktop background once to eliminate per-frame alpha blending.
            dcDimmed = CreateCompatibleDC(screenDc);
            bmpDimmed = CreateCompatibleBitmap(screenDc, w, h);
            oldDimmed = SelectObject(dcDimmed, bmpDimmed);
            PatBlt(dcDimmed, 0, 0, w, h, Blackness);
            var blend = new BlendFunction
            {
                BlendOp = 0, // AC_SRC_OVER
                BlendFlags = 0,
                SourceConstantAlpha = 135,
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
                virtualBounds, settings, notifySaved, notifyError);
        }
        catch
        {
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
        _handleDrawSize = Math.Max(6, (int)Math.Round(6 * _dpiScale));
        _handleHitSize = Math.Max(14, (int)Math.Round(14 * _dpiScale));
        _magnifierZoom = Math.Max(6, (int)Math.Round(6 * _dpiScale));
        _magnifierBoxSize = MagnifierSampleSize * _magnifierZoom;
        _magnifierInfoHeight = (int)Math.Round(46 * _dpiScale);
        _toolbarHeight = (int)Math.Round(36 * _dpiScale);
        _toolbarButtonWidth = (int)Math.Round(68 * _dpiScale);
        _toolbarPadding = (int)Math.Round(6 * _dpiScale);
        _borderThickness = Math.Max(2f, 2f * _dpiScale);

        _uiFont?.Dispose();
        _smallMonoFont?.Dispose();
        _borderPen?.Dispose();
        _saveIconPen?.Dispose();
        _cancelIconPen?.Dispose();
        _confirmIconPen?.Dispose();
        _magnifierCrossPen?.Dispose();

        _uiFont = new Font("Microsoft YaHei UI", 13f * _dpiScale, GraphicsUnit.Pixel);
        _smallMonoFont = new Font("Consolas", 12f * _dpiScale, GraphicsUnit.Pixel);
        _borderPen = new Pen(WeChatGreen, _borderThickness);

        float iconStroke = Math.Max(1.8f, 1.6f * _dpiScale);
        _saveIconPen = CreateRoundPen(Color.White, iconStroke);
        _cancelIconPen = CreateRoundPen(Color.FromArgb(255, 130, 130), iconStroke);
        _confirmIconPen = CreateRoundPen(WeChatGreen, iconStroke);
        _magnifierCrossPen = new Pen(Color.FromArgb(210, WeChatGreen), Math.Max(1f, _dpiScale));
    }

    private static Pen CreateRoundPen(Color color, float width) =>
        new(color, width)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };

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
        Activate();
        Focus();
        Point clientCursor = PointToClient(Cursor.Position);
        _mousePos = clientCursor;
        _hasMousePos = true;

        Rectangle currentScreen = GetLocalScreenBounds(clientCursor);
        if (currentScreen.Width > 0 && currentScreen.Height > 0)
        {
            _selection = currentScreen;
            _state = CaptureState.Selected;
            _isFullScreenSelection = true;
            _pendingReselectFromFullScreen = false;
            UpdateToolbarBounds();
        }

        Invalidate();
    }

    protected override void OnPaintBackground(PaintEventArgs pevent)
    {
        // Opaque custom double-buffered surface; skip background erase to prevent flicker.
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Rectangle clip = Rectangle.Intersect(e.ClipRectangle, ClientRectangle);
        if (clip.Width <= 0 || clip.Height <= 0) return;

        // 1. Copy pre-baked dimmed desktop for the dirty region.
        BitBlt(_dcBack, clip.X, clip.Y, clip.Width, clip.Height, _dcDimmed, clip.X, clip.Y, Srccopy);

        // 2. Copy crisp original pixels inside the selected region.
        if (_selection.Width > 0 && _selection.Height > 0)
        {
            Rectangle selClip = Rectangle.Intersect(_selection, clip);
            if (!selClip.IsEmpty)
            {
                BitBlt(_dcBack, selClip.X, selClip.Y, selClip.Width, selClip.Height, _dcFull, selClip.X, selClip.Y, Srccopy);
            }
        }

        bool showMagnifier = _hasMousePos && _state is CaptureState.Idle or CaptureState.Selecting or CaptureState.Resizing;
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
                // Fill black background behind zoom box for out-of-screen border pixels, then StretchBlt directly.
                PatBlt(_dcBack, magZoomRect.X, magZoomRect.Y, magZoomRect.Width, magZoomRect.Height, Blackness);
                BlitMagnifierPixels(_dcBack, magZoomRect, magCenterX, magCenterY);
            }
        }

        // 3. Draw lightweight vector UI onto _dcBack within clip.
        using (Graphics bg = Graphics.FromHdc(_dcBack))
        {
            bg.SetClip(clip);

            if (_selection.Width > 0 && _selection.Height > 0)
            {
                DrawSelectionBorderAndHandles(bg, _selection, clip);
                Rectangle badgeRect = ComputeDimensionBadgeRect(_selection, out string badgeText);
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

            if (_state == CaptureState.Selected)
            {
                UpdateToolbarBounds();
                if (!_toolbarRect.IsEmpty && _toolbarRect.IntersectsWith(clip))
                {
                    DrawToolbar(bg);
                }
            }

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

        // 4. Atomic blit from back buffer to window DC.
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
        int desiredRight = desiredLeft + MagnifierSampleSize;
        int desiredBottom = desiredTop + MagnifierSampleSize;

        int srcLeft = Math.Max(0, desiredLeft);
        int srcTop = Math.Max(0, desiredTop);
        int srcRight = Math.Min(_virtualBounds.Width, desiredRight);
        int srcBottom = Math.Min(_virtualBounds.Height, desiredBottom);

        int srcW = srcRight - srcLeft;
        int srcH = srcBottom - srcTop;
        if (srcW <= 0 || srcH <= 0) return;

        int dstX = zoomRect.X + (srcLeft - desiredLeft) * _magnifierZoom;
        int dstY = zoomRect.Y + (srcTop - desiredTop) * _magnifierZoom;
        int dstW = srcW * _magnifierZoom;
        int dstH = srcH * _magnifierZoom;

        SetStretchBltMode(targetDc, ColorOnColor);
        StretchBlt(targetDc, dstX, dstY, dstW, dstH, _dcFull, srcLeft, srcTop, srcW, srcH, Srccopy);
    }

    private void DrawSelectionBorderAndHandles(Graphics g, Rectangle sel, Rectangle clip)
    {
        int borderExpand = (int)Math.Ceiling(_borderThickness) + _handleDrawSize;
        var expanded = Rectangle.Inflate(sel, borderExpand, borderExpand);
        if (!expanded.IntersectsWith(clip)) return;

        float inset = _borderThickness / 2f;
        g.DrawRectangle(_borderPen, sel.X + inset, sel.Y + inset, Math.Max(1f, sel.Width - _borderThickness), Math.Max(1f, sel.Height - _borderThickness));

        if (_state is CaptureState.Selected or CaptureState.Moving or CaptureState.Resizing)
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
        text = _isFullScreenSelection
            ? $"全屏 {sel.Width} × {sel.Height}"
            : $"{sel.Width} × {sel.Height}";
        Size textSize = TextRenderer.MeasureText(text, _smallMonoFont, Size.Empty, TextFormatFlags.NoPadding);
        int padX = (int)Math.Round(14 * _dpiScale);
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
        using GraphicsPath path = CreateRoundedRectPath(badgeRect, Math.Max(4, (int)Math.Round(4 * _dpiScale)));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.FillPath(_badgeBgBrush, path);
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

        uint colorRef = GetPixel(_dcFull, centerX, centerY);
        Color pixel = Color.FromArgb(
            (int)(colorRef & 0xFF),
            (int)((colorRef >> 8) & 0xFF),
            (int)((colorRef >> 16) & 0xFF));

        string coordText = $"({centerX + _virtualBounds.Left}, {centerY + _virtualBounds.Top})";
        string hexText = $"#{pixel.R:X2}{pixel.G:X2}{pixel.B:X2}";

        int pad = (int)Math.Round(8 * _dpiScale);
        int swatchSize = Math.Max(10, (int)Math.Round(12 * _dpiScale));
        int line1Y = infoRect.Y + (int)Math.Round(5 * _dpiScale);
        int line2Y = infoRect.Y + (int)Math.Round(24 * _dpiScale);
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
            new Rectangle(infoRect.X + pad, line1Y, infoRect.Width - pad * 2, (int)Math.Round(18 * _dpiScale)),
            Color.FromArgb(215, 215, 215),
            TextFormatFlags.Left | TextFormatFlags.NoPadding);

        TextRenderer.DrawText(
            g,
            hexText,
            _smallMonoFont,
            new Rectangle(swatchRect.Right + (int)Math.Round(6 * _dpiScale), line2Y, infoRect.Width - swatchSize - pad * 3, (int)Math.Round(18 * _dpiScale)),
            Color.White,
            TextFormatFlags.Left | TextFormatFlags.NoPadding);

        g.DrawRectangle(_magnifierBorderPen, outerRect.X, outerRect.Y, outerRect.Width - 1, outerRect.Height - 1);
    }

    private void UpdateToolbarBounds()
    {
        if (_state != CaptureState.Selected || _selection.Width <= 0 || _selection.Height <= 0)
        {
            _toolbarRect = Rectangle.Empty;
            _btnSaveRect = Rectangle.Empty;
            _btnCancelRect = Rectangle.Empty;
            _btnConfirmRect = Rectangle.Empty;
            return;
        }

        int totalW = _toolbarButtonWidth * 3 + _toolbarPadding * 4;
        int totalH = _toolbarHeight;
        Rectangle screenBounds = GetLocalScreenBounds(new Point(_selection.Right - 1, _selection.Bottom - 1));
        int gap = (int)Math.Round(8 * _dpiScale);
        int innerMargin = (int)Math.Round(14 * _dpiScale);
        int edgeMargin = (int)Math.Round(6 * _dpiScale);

        int x = _selection.Right - totalW;
        int y = _selection.Bottom + gap;

        if (y + totalH > screenBounds.Bottom - edgeMargin)
        {
            y = _selection.Top - totalH - gap;
        }
        if (y < screenBounds.Top + edgeMargin)
        {
            y = _selection.Bottom - totalH - innerMargin;
            x = _selection.Right - totalW - innerMargin;
        }

        x = Math.Clamp(x, screenBounds.Left + edgeMargin, Math.Max(screenBounds.Left + edgeMargin, screenBounds.Right - totalW - edgeMargin));
        y = Math.Clamp(y, screenBounds.Top + edgeMargin, Math.Max(screenBounds.Top + edgeMargin, screenBounds.Bottom - totalH - edgeMargin));

        _toolbarRect = new Rectangle(x, y, totalW, totalH);
        int btnY = y + Math.Max(3, (int)Math.Round(4 * _dpiScale));
        int btnH = totalH - Math.Max(6, (int)Math.Round(8 * _dpiScale));
        _btnSaveRect = new Rectangle(x + _toolbarPadding, btnY, _toolbarButtonWidth, btnH);
        _btnCancelRect = new Rectangle(_btnSaveRect.Right + _toolbarPadding, btnY, _toolbarButtonWidth, btnH);
        _btnConfirmRect = new Rectangle(_btnCancelRect.Right + _toolbarPadding, btnY, _toolbarButtonWidth, btnH);
    }

    private void DrawToolbar(Graphics g)
    {
        if (_toolbarRect.IsEmpty) return;

        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (GraphicsPath bgPath = CreateRoundedRectPath(_toolbarRect, Math.Max(5, (int)Math.Round(6 * _dpiScale))))
        {
            g.FillPath(_toolbarBgBrush, bgPath);
            g.DrawPath(_toolbarBorderPen, bgPath);
        }

        DrawToolbarButton(g, _btnSaveRect, "保存", ToolbarAction.Save, _saveIconPen, _hoverSaveBrush);
        DrawToolbarButton(g, _btnCancelRect, "取消", ToolbarAction.Cancel, _cancelIconPen, _hoverCancelBrush);
        DrawToolbarButton(g, _btnConfirmRect, "完成", ToolbarAction.Confirm, _confirmIconPen, _hoverConfirmBrush);
        g.SmoothingMode = SmoothingMode.Default;
    }

    private void DrawToolbarButton(Graphics g, Rectangle rect, string label, ToolbarAction action, Pen iconPen, SolidBrush hoverBrush)
    {
        if (_hoveredAction == action)
        {
            using GraphicsPath hoverPath = CreateRoundedRectPath(rect, Math.Max(3, (int)Math.Round(4 * _dpiScale)));
            g.FillPath(hoverBrush, hoverPath);
        }

        int iconX = rect.X + (int)Math.Round(9 * _dpiScale);
        int iconCenterY = rect.Y + rect.Height / 2;
        int u = Math.Max(1, (int)Math.Round(_dpiScale));

        switch (action)
        {
            case ToolbarAction.Save:
                g.DrawLine(iconPen, iconX + 5 * u, iconCenterY - 5 * u, iconX + 5 * u, iconCenterY + 2 * u);
                g.DrawLine(iconPen, iconX + 2 * u, iconCenterY - 1 * u, iconX + 5 * u, iconCenterY + 2 * u);
                g.DrawLine(iconPen, iconX + 8 * u, iconCenterY - 1 * u, iconX + 5 * u, iconCenterY + 2 * u);
                g.DrawLine(iconPen, iconX + 1 * u, iconCenterY + 5 * u, iconX + 9 * u, iconCenterY + 5 * u);
                break;
            case ToolbarAction.Cancel:
                g.DrawLine(iconPen, iconX + 1 * u, iconCenterY - 4 * u, iconX + 9 * u, iconCenterY + 4 * u);
                g.DrawLine(iconPen, iconX + 9 * u, iconCenterY - 4 * u, iconX + 1 * u, iconCenterY + 4 * u);
                break;
            case ToolbarAction.Confirm:
                g.DrawLine(iconPen, iconX + 1 * u, iconCenterY, iconX + 4 * u, iconCenterY + 4 * u);
                g.DrawLine(iconPen, iconX + 4 * u, iconCenterY + 4 * u, iconX + 10 * u, iconCenterY - 4 * u);
                break;
        }

        int textOffset = (int)Math.Round(23 * _dpiScale);
        var textRect = new Rectangle(rect.X + textOffset, rect.Y, rect.Width - textOffset - (int)Math.Round(2 * _dpiScale), rect.Height);
        TextRenderer.DrawText(
            g,
            label,
            _uiFont,
            textRect,
            action == ToolbarAction.Confirm ? WeChatGreen : Color.White,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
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
            Invalidate(Rectangle.Inflate(_lastBadgeRect, 2, 2));
        }

        if (newSel.Width > 0 && newSel.Height > 0)
        {
            Rectangle nextBadge = ComputeDimensionBadgeRect(newSel, out _);
            Invalidate(Rectangle.Inflate(nextBadge, 2, 2));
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

        // For moving or resizing, invalidate the union when small/moderate, or border + exposed strips.
        Rectangle union = Rectangle.Union(oldSel, newSel);
        Invalidate(Rectangle.Inflate(union, pad, pad));
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);

        if (e.Button == MouseButtons.Right)
        {
            if (_isFullScreenSelection)
            {
                Close();
            }
            else if (_selection.Width > 0 && _selection.Height > 0)
            {
                _selection = Rectangle.Empty;
                _state = CaptureState.Idle;
                _hoveredAction = ToolbarAction.None;
                Cursor = Cursors.Cross;
                Invalidate();
            }
            else
            {
                Close();
            }
            return;
        }

        if (e.Button != MouseButtons.Left) return;

        if (_state == CaptureState.Selected)
        {
            ToolbarAction hitAction = HitTestToolbar(e.Location);
            if (hitAction != ToolbarAction.None)
            {
                ExecuteToolbarAction(hitAction);
                return;
            }

            ResizeHandle handle = HitTestHandle(_selection, e.Location);
            if (handle != ResizeHandle.None)
            {
                _isFullScreenSelection = false;
                _state = CaptureState.Resizing;
                _activeHandle = handle;
                _dragStart = e.Location;
                _initialSelection = _selection;
                Invalidate();
                return;
            }

            if (_selection.Contains(e.Location))
            {
                if (_isFullScreenSelection)
                {
                    _pendingReselectFromFullScreen = true;
                    _dragStart = e.Location;
                }
                else
                {
                    _state = CaptureState.Moving;
                    _dragStart = e.Location;
                    _initialSelection = _selection;
                    Cursor = Cursors.SizeAll;
                }
                return;
            }

            // Clicked outside current selection: start a fresh selection.
            _isFullScreenSelection = false;
            _state = CaptureState.Selecting;
            _dragStart = e.Location;
            _selection = new Rectangle(e.Location, Size.Empty);
            Invalidate();
            return;
        }

        if (_state == CaptureState.Idle)
        {
            _isFullScreenSelection = false;
            _state = CaptureState.Selecting;
            _dragStart = e.Location;
            _selection = new Rectangle(e.Location, Size.Empty);
            Invalidate();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _mousePos = e.Location;
        _hasMousePos = true;

        if (_pendingReselectFromFullScreen)
        {
            int dragThreshold = Math.Max(4, (int)Math.Round(4 * _dpiScale));
            if (Math.Abs(e.X - _dragStart.X) >= dragThreshold || Math.Abs(e.Y - _dragStart.Y) >= dragThreshold)
            {
                _pendingReselectFromFullScreen = false;
                _isFullScreenSelection = false;
                _state = CaptureState.Selecting;
                _selection = NormalizeRect(_dragStart, ClampToClient(e.Location));
                Cursor = Cursors.Cross;
                Invalidate();
            }
            return;
        }

        switch (_state)
        {
            case CaptureState.Idle:
                Cursor = Cursors.Cross;
                InvalidateMagnifierDirty(e.Location);
                break;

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

            case CaptureState.Selected:
                ToolbarAction hovered = HitTestToolbar(e.Location);
                if (hovered != _hoveredAction)
                {
                    _hoveredAction = hovered;
                    if (!_toolbarRect.IsEmpty)
                    {
                        Invalidate(_toolbarRect);
                    }
                }

                if (hovered != ToolbarAction.None)
                {
                    Cursor = Cursors.Hand;
                }
                else
                {
                    ResizeHandle handle = HitTestHandle(_selection, e.Location);
                    Cursor = handle != ResizeHandle.None
                        ? GetCursorForHandle(handle)
                        : (!_isFullScreenSelection && _selection.Contains(e.Location)) ? Cursors.SizeAll : Cursors.Cross;
                }
                break;
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;

        if (_pendingReselectFromFullScreen)
        {
            _pendingReselectFromFullScreen = false;
            return;
        }

        if (_state == CaptureState.Selecting)
        {
            if (_selection.Width < 3 || _selection.Height < 3)
            {
                _selection = Rectangle.Empty;
                _state = CaptureState.Idle;
            }
            else
            {
                _state = CaptureState.Selected;
            }
            Invalidate();
        }
        else if (_state is CaptureState.Moving or CaptureState.Resizing)
        {
            _state = CaptureState.Selected;
            _activeHandle = ResizeHandle.None;
            Invalidate();
        }
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        _pendingReselectFromFullScreen = false;
        if (e.Button == MouseButtons.Left &&
            _state == CaptureState.Selected &&
            _selection.Contains(e.Location) &&
            HitTestToolbar(e.Location) == ToolbarAction.None)
        {
            CopySelectionToClipboardAndClose();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (e.KeyCode == Keys.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }

        if (e.Control && e.KeyCode == Keys.A)
        {
            e.Handled = true;
            Point targetPt = _hasMousePos ? _mousePos : PointToClient(Cursor.Position);
            Rectangle currentScreen = GetLocalScreenBounds(targetPt);
            if (currentScreen.Width > 0 && currentScreen.Height > 0)
            {
                _selection = currentScreen;
                _state = CaptureState.Selected;
                _isFullScreenSelection = true;
                _pendingReselectFromFullScreen = false;
                UpdateToolbarBounds();
                Invalidate();
            }
            return;
        }

        if (_state != CaptureState.Selected || _selection.Width <= 0 || _selection.Height <= 0)
        {
            return;
        }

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

        int step = e.Shift ? 10 : 1;
        int stepX = e.KeyCode == Keys.Left ? -step : e.KeyCode == Keys.Right ? step : 0;
        int stepY = e.KeyCode == Keys.Up ? -step : e.KeyCode == Keys.Down ? step : 0;
        if (stepX != 0 || stepY != 0)
        {
            e.Handled = true;
            _isFullScreenSelection = false;
            int newX = Math.Clamp(_selection.X + stepX, 0, Math.Max(0, ClientSize.Width - _selection.Width));
            int newY = Math.Clamp(_selection.Y + stepY, 0, Math.Max(0, ClientSize.Height - _selection.Height));
            _selection = new Rectangle(newX, newY, _selection.Width, _selection.Height);
            UpdateToolbarBounds();
            Invalidate();
        }
    }

    private void ExecuteToolbarAction(ToolbarAction action)
    {
        switch (action)
        {
            case ToolbarAction.Save:
                SaveSelectionToFile();
                break;
            case ToolbarAction.Cancel:
                Close();
                break;
            case ToolbarAction.Confirm:
                CopySelectionToClipboardAndClose();
                break;
        }
    }

    private ToolbarAction HitTestToolbar(Point pt)
    {
        if (_state != CaptureState.Selected || _toolbarRect.IsEmpty) return ToolbarAction.None;
        if (_btnSaveRect.Contains(pt)) return ToolbarAction.Save;
        if (_btnCancelRect.Contains(pt)) return ToolbarAction.Cancel;
        if (_btnConfirmRect.Contains(pt)) return ToolbarAction.Confirm;
        return ToolbarAction.None;
    }

    private Bitmap CropSelection()
    {
        var rect = Rectangle.Intersect(_selection, new Rectangle(0, 0, _virtualBounds.Width, _virtualBounds.Height));
        // Use Format32bppRgb so GDI BitBlt does not leave zeroed alpha bytes that make PNGs transparent.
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

    private void CopySelectionToClipboardAndClose()
    {
        if (_selection.Width <= 0 || _selection.Height <= 0) return;

        try
        {
            using Bitmap cropped = CropSelection();
            Clipboard.SetDataObject(cropped, copy: true, retryTimes: 10, retryDelay: 50);
            Close();
        }
        catch (Exception ex)
        {
            _notifyError?.Invoke($"复制到剪贴板失败：{ex.Message}");
            Close();
        }
    }

    private void SaveSelectionToFile()
    {
        if (_selection.Width <= 0 || _selection.Height <= 0) return;

        using Bitmap cropped = CropSelection();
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

    private static Rectangle NormalizeRect(Point p1, Point p2)
    {
        int x = Math.Min(p1.X, p2.X);
        int y = Math.Min(p1.Y, p2.Y);
        int w = Math.Abs(p1.X - p2.X);
        int h = Math.Abs(p1.Y - p2.Y);
        return new Rectangle(x, y, w, h);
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
            if (hitRect.Contains(pt))
            {
                return handles[i];
            }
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
        int left = init.Left;
        int top = init.Top;
        int right = init.Right;
        int bottom = init.Bottom;

        switch (handle)
        {
            case ResizeHandle.TopLeft:
                left = current.X;
                top = current.Y;
                break;
            case ResizeHandle.Top:
                top = current.Y;
                break;
            case ResizeHandle.TopRight:
                right = current.X;
                top = current.Y;
                break;
            case ResizeHandle.Right:
                right = current.X;
                break;
            case ResizeHandle.BottomRight:
                right = current.X;
                bottom = current.Y;
                break;
            case ResizeHandle.Bottom:
                bottom = current.Y;
                break;
            case ResizeHandle.BottomLeft:
                left = current.X;
                bottom = current.Y;
                break;
            case ResizeHandle.Left:
                left = current.X;
                break;
        }

        int x1 = Math.Min(left, right);
        int y1 = Math.Min(top, bottom);
        int x2 = Math.Max(left, right);
        int y2 = Math.Max(top, bottom);
        return new Rectangle(x1, y1, Math.Max(4, x2 - x1), Math.Max(4, y2 - y1));
    }

    private static GraphicsPath CreateRoundedRectPath(Rectangle rect, int radius)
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

    private static void ReleaseGdiPair(IntPtr dc, IntPtr bmp, IntPtr oldBmp)
    {
        if (dc != IntPtr.Zero)
        {
            if (oldBmp != IntPtr.Zero)
            {
                SelectObject(dc, oldBmp);
            }
            if (bmp != IntPtr.Zero)
            {
                DeleteObject(bmp);
            }
            DeleteDC(dc);
        }
        else if (bmp != IntPtr.Zero)
        {
            DeleteObject(bmp);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (!_gdiDisposed)
        {
            _gdiDisposed = true;
            ReleaseGdiPair(_dcBack, _bmpBack, _oldBack);
            ReleaseGdiPair(_dcDimmed, _bmpDimmed, _oldDimmed);
            ReleaseGdiPair(_dcFull, _bmpFull, _oldFull);
        }

        if (disposing)
        {
            _uiFont?.Dispose();
            _smallMonoFont?.Dispose();
            _borderPen?.Dispose();
            _saveIconPen?.Dispose();
            _cancelIconPen?.Dispose();
            _confirmIconPen?.Dispose();
            _magnifierCrossPen?.Dispose();
            _handleFillBrush.Dispose();
            _handleOutlinePen.Dispose();
            _badgeBgBrush.Dispose();
            _magnifierBgBrush.Dispose();
            _magnifierBorderPen.Dispose();
            _swatchBorderPen.Dispose();
            _toolbarBgBrush.Dispose();
            _toolbarBorderPen.Dispose();
            _hoverSaveBrush.Dispose();
            _hoverCancelBrush.Dispose();
            _hoverConfirmBrush.Dispose();
        }
        base.Dispose(disposing);
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int X,
        int Y,
        int cx,
        int cy,
        uint uFlags);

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
    private static extern bool BitBlt(
        IntPtr hdc,
        int x,
        int y,
        int cx,
        int cy,
        IntPtr hdcSrc,
        int x1,
        int y1,
        uint rop);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PatBlt(IntPtr hdc, int x, int y, int w, int h, uint rop);

    [DllImport("gdi32.dll")]
    private static extern int SetStretchBltMode(IntPtr hdc, int mode);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StretchBlt(
        IntPtr hdcDest,
        int xDest,
        int yDest,
        int wDest,
        int hDest,
        IntPtr hdcSrc,
        int xSrc,
        int ySrc,
        int wSrc,
        int hSrc,
        uint rop);

    [DllImport("gdi32.dll")]
    private static extern uint GetPixel(IntPtr hdc, int x, int y);

    [DllImport("msimg32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AlphaBlend(
        IntPtr hdcDest,
        int xoriginDest,
        int yoriginDest,
        int wDest,
        int hDest,
        IntPtr hdcSrc,
        int xoriginSrc,
        int yoriginSrc,
        int wSrc,
        int hSrc,
        BlendFunction ftn);
}
