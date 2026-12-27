using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace QuickShot;

public enum AnnotationTool
{
    None,
    Rect,
    Ellipse,
    Arrow,
    Brush,
    Highlighter,
    Mosaic,
    Text,
    StepNumber
}

public enum MosaicStyle
{
    Pixelate = 0,
    Blur = 1
}

/// <summary>
/// Lazily generates and caches pixelated and Gaussian-blurred surfaces from the captured desktop
/// so painting mosaic/blur strokes runs at full monitor refresh rate (165Hz+) with full Undo/Redo.
/// </summary>
public sealed class MosaicSurfaceCache : IDisposable
{
    private readonly Func<Rectangle, Bitmap> _cropProvider;
    private Rectangle _cachedBounds = Rectangle.Empty;
    private Bitmap? _pixelatedBmp;
    private TextureBrush? _pixelatedBrush;
    private Bitmap? _blurredBmp;
    private TextureBrush? _blurredBrush;
    private int _lastPixelBlock;
    private int _lastBlurRadius;

    public MosaicSurfaceCache(Func<Rectangle, Bitmap> cropProvider)
    {
        _cropProvider = cropProvider;
    }

    public TextureBrush GetBrush(MosaicStyle style, Rectangle requiredRegion, float dpiScale)
    {
        int blockSize = Math.Max(8, (int)Math.Round(11 * dpiScale));
        int blurRadius = Math.Max(7, (int)Math.Round(10 * dpiScale));

        bool needRegen =
            _cachedBounds.IsEmpty ||
            !_cachedBounds.Contains(requiredRegion) ||
            _lastPixelBlock != blockSize ||
            _lastBlurRadius != blurRadius;

        if (needRegen)
        {
            DisposeTextures();
            Rectangle padded = Rectangle.Inflate(requiredRegion, 48, 48);
            if (!_cachedBounds.IsEmpty)
            {
                padded = Rectangle.Union(padded, _cachedBounds);
            }

            using Bitmap raw = _cropProvider(padded);
            _cachedBounds = new Rectangle(padded.X, padded.Y, raw.Width, raw.Height);
            _lastPixelBlock = blockSize;
            _lastBlurRadius = blurRadius;

            _pixelatedBmp = BuildPixelated(raw, blockSize);
            _pixelatedBrush = new TextureBrush(_pixelatedBmp, WrapMode.Clamp);
            _pixelatedBrush.TranslateTransform(_cachedBounds.X, _cachedBounds.Y);

            _blurredBmp = BuildGaussianBlur(raw, blurRadius);
            _blurredBrush = new TextureBrush(_blurredBmp, WrapMode.Clamp);
            _blurredBrush.TranslateTransform(_cachedBounds.X, _cachedBounds.Y);
        }

        return style == MosaicStyle.Blur ? _blurredBrush! : _pixelatedBrush!;
    }

    private static unsafe Bitmap BuildPixelated(Bitmap source, int blockSize)
    {
        int w = source.Width;
        int h = source.Height;
        var dest = new Bitmap(w, h, PixelFormat.Format32bppRgb);

        BitmapData srcData = source.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        BitmapData dstData = dest.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        try
        {
            byte* srcBase = (byte*)srcData.Scan0;
            byte* dstBase = (byte*)dstData.Scan0;
            int srcStride = srcData.Stride;
            int dstStride = dstData.Stride;

            for (int by = 0; by < h; by += blockSize)
            {
                int yEnd = Math.Min(h, by + blockSize);
                for (int bx = 0; bx < w; bx += blockSize)
                {
                    int xEnd = Math.Min(w, bx + blockSize);
                    long sumB = 0, sumG = 0, sumR = 0;
                    int count = 0;

                    for (int y = by; y < yEnd; y++)
                    {
                        byte* row = srcBase + y * srcStride + bx * 4;
                        for (int x = bx; x < xEnd; x++)
                        {
                            sumB += row[0];
                            sumG += row[1];
                            sumR += row[2];
                            row += 4;
                            count++;
                        }
                    }

                    byte avgB = (byte)(sumB / count);
                    byte avgG = (byte)(sumG / count);
                    byte avgR = (byte)(sumR / count);

                    for (int y = by; y < yEnd; y++)
                    {
                        byte* row = dstBase + y * dstStride + bx * 4;
                        for (int x = bx; x < xEnd; x++)
                        {
                            row[0] = avgB;
                            row[1] = avgG;
                            row[2] = avgR;
                            row[3] = 255;
                            row += 4;
                        }
                    }
                }
            }
        }
        finally
        {
            source.UnlockBits(srcData);
            dest.UnlockBits(dstData);
        }

        return dest;
    }

    /// <summary>
    /// Fast 3-pass separable box blur approximating a true Gaussian kernel in O(W*H) time.
    /// </summary>
    private static unsafe Bitmap BuildGaussianBlur(Bitmap source, int radius)
    {
        int w = source.Width;
        int h = source.Height;
        var dest = new Bitmap(w, h, PixelFormat.Format32bppRgb);

        byte[] bufA = new byte[w * h * 4];
        byte[] bufB = new byte[w * h * 4];

        BitmapData srcData = source.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            byte* srcBase = (byte*)srcData.Scan0;
            int stride = srcData.Stride;
            for (int y = 0; y < h; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy((IntPtr)(srcBase + y * stride), bufA, y * w * 4, w * 4);
            }
        }
        finally
        {
            source.UnlockBits(srcData);
        }

        int passRadius = Math.Max(2, radius);
        for (int pass = 0; pass < 3; pass++)
        {
            BoxBlurHorizontal(bufA, bufB, w, h, passRadius);
            BoxBlurVertical(bufB, bufA, w, h, passRadius);
        }

        BitmapData dstData = dest.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        try
        {
            byte* dstBase = (byte*)dstData.Scan0;
            int stride = dstData.Stride;
            for (int y = 0; y < h; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(bufA, y * w * 4, (IntPtr)(dstBase + y * stride), w * 4);
            }
        }
        finally
        {
            dest.UnlockBits(dstData);
        }

        return dest;
    }

    private static void BoxBlurHorizontal(byte[] src, byte[] dst, int w, int h, int r)
    {
        int div = r * 2 + 1;
        for (int y = 0; y < h; y++)
        {
            int rowOff = y * w * 4;
            int sumB = 0, sumG = 0, sumR = 0;

            for (int i = -r; i <= r; i++)
            {
                int cx = Math.Clamp(i, 0, w - 1);
                int idx = rowOff + cx * 4;
                sumB += src[idx];
                sumG += src[idx + 1];
                sumR += src[idx + 2];
            }

            for (int x = 0; x < w; x++)
            {
                int outIdx = rowOff + x * 4;
                dst[outIdx] = (byte)(sumB / div);
                dst[outIdx + 1] = (byte)(sumG / div);
                dst[outIdx + 2] = (byte)(sumR / div);
                dst[outIdx + 3] = 255;

                int prevX = Math.Clamp(x - r, 0, w - 1);
                int nextX = Math.Clamp(x + r + 1, 0, w - 1);
                int prevIdx = rowOff + prevX * 4;
                int nextIdx = rowOff + nextX * 4;

                sumB += src[nextIdx] - src[prevIdx];
                sumG += src[nextIdx + 1] - src[prevIdx + 1];
                sumR += src[nextIdx + 2] - src[prevIdx + 2];
            }
        }
    }

    private static void BoxBlurVertical(byte[] src, byte[] dst, int w, int h, int r)
    {
        int div = r * 2 + 1;
        int stride = w * 4;
        for (int x = 0; x < w; x++)
        {
            int colOff = x * 4;
            int sumB = 0, sumG = 0, sumR = 0;

            for (int i = -r; i <= r; i++)
            {
                int cy = Math.Clamp(i, 0, h - 1);
                int idx = cy * stride + colOff;
                sumB += src[idx];
                sumG += src[idx + 1];
                sumR += src[idx + 2];
            }

            for (int y = 0; y < h; y++)
            {
                int outIdx = y * stride + colOff;
                dst[outIdx] = (byte)(sumB / div);
                dst[outIdx + 1] = (byte)(sumG / div);
                dst[outIdx + 2] = (byte)(sumR / div);
                dst[outIdx + 3] = 255;

                int prevY = Math.Clamp(y - r, 0, h - 1);
                int nextY = Math.Clamp(y + r + 1, 0, h - 1);
                int prevIdx = prevY * stride + colOff;
                int nextIdx = nextY * stride + colOff;

                sumB += src[nextIdx] - src[prevIdx];
                sumG += src[nextIdx + 1] - src[prevIdx + 1];
                sumR += src[nextIdx + 2] - src[prevIdx + 2];
            }
        }
    }

    private void DisposeTextures()
    {
        _pixelatedBrush?.Dispose();
        _pixelatedBrush = null;
        _pixelatedBmp?.Dispose();
        _pixelatedBmp = null;
        _blurredBrush?.Dispose();
        _blurredBrush = null;
        _blurredBmp?.Dispose();
        _blurredBmp = null;
    }

    public void Dispose()
    {
        DisposeTextures();
        _cachedBounds = Rectangle.Empty;
    }
}

public abstract class AnnotationItem
{
    public Color Color { get; set; }
    public float StrokeWidth { get; set; }

    public abstract void Render(Graphics g, MosaicSurfaceCache? mosaicCache, Rectangle selectionBounds, float dpiScale);
}

public sealed class RectAnnotation : AnnotationItem
{
    public Rectangle Bounds { get; set; }

    public override void Render(Graphics g, MosaicSurfaceCache? mosaicCache, Rectangle selectionBounds, float dpiScale)
    {
        if (Bounds.Width < 1 || Bounds.Height < 1) return;
        using var pen = new Pen(Color, StrokeWidth) { LineJoin = LineJoin.Miter };
        g.DrawRectangle(pen, Bounds);
    }
}

public sealed class EllipseAnnotation : AnnotationItem
{
    public Rectangle Bounds { get; set; }

    public override void Render(Graphics g, MosaicSurfaceCache? mosaicCache, Rectangle selectionBounds, float dpiScale)
    {
        if (Bounds.Width < 1 || Bounds.Height < 1) return;
        using var pen = new Pen(Color, StrokeWidth);
        g.DrawEllipse(pen, Bounds);
    }
}

/// <summary>
/// QQ/WeChat-style sleek tapered filled polygon arrow.
/// </summary>
public sealed class ArrowAnnotation : AnnotationItem
{
    public Point Start { get; set; }
    public Point End { get; set; }

    public override void Render(Graphics g, MosaicSurfaceCache? mosaicCache, Rectangle selectionBounds, float dpiScale)
    {
        float dx = End.X - Start.X;
        float dy = End.Y - Start.Y;
        float len = MathF.Sqrt(dx * dx + dy * dy);
        if (len < 3f) return;

        float ux = dx / len;
        float uy = dy / len;
        float px = -uy;
        float py = ux;

        float baseHead = StrokeWidth * 4.6f;
        float headLen = Math.Clamp(len * 0.36f, Math.Min(len * 0.85f, baseHead * 0.65f), baseHead * 1.35f);
        float headHalfW = headLen * 0.44f;
        float neckHalfW = Math.Max(StrokeWidth * 0.62f, headHalfW * 0.36f);
        float tailHalfW = Math.Max(0.8f, StrokeWidth * 0.22f);

        float neckX = End.X - ux * headLen * 0.82f;
        float neckY = End.Y - uy * headLen * 0.82f;
        float wingBaseX = End.X - ux * headLen;
        float wingBaseY = End.Y - uy * headLen;

        PointF[] poly =
        [
            new PointF(Start.X + px * tailHalfW, Start.Y + py * tailHalfW),
            new PointF(neckX + px * neckHalfW, neckY + py * neckHalfW),
            new PointF(wingBaseX + px * headHalfW, wingBaseY + py * headHalfW),
            new PointF(End.X, End.Y),
            new PointF(wingBaseX - px * headHalfW, wingBaseY - py * headHalfW),
            new PointF(neckX - px * neckHalfW, neckY - py * neckHalfW),
            new PointF(Start.X - px * tailHalfW, Start.Y - py * tailHalfW)
        ];

        using var brush = new SolidBrush(Color);
        g.FillPolygon(brush, poly);
    }
}

public sealed class BrushAnnotation : AnnotationItem
{
    public List<Point> Points { get; } = [];

    public override void Render(Graphics g, MosaicSurfaceCache? mosaicCache, Rectangle selectionBounds, float dpiScale)
    {
        if (Points.Count == 0) return;

        if (Points.Count == 1)
        {
            using var dotBrush = new SolidBrush(Color);
            float r = StrokeWidth / 2f;
            g.FillEllipse(dotBrush, Points[0].X - r, Points[0].Y - r, StrokeWidth, StrokeWidth);
            return;
        }

        using var pen = new Pen(Color, StrokeWidth)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };

        if (Points.Count == 2)
        {
            g.DrawLine(pen, Points[0], Points[1]);
            return;
        }

        using var path = BuildSmoothPath(Points);
        g.DrawPath(pen, path);
    }

    internal static GraphicsPath BuildSmoothPath(List<Point> pts)
    {
        var path = new GraphicsPath();
        path.AddLine(pts[0], new PointF((pts[0].X + pts[1].X) / 2f, (pts[0].Y + pts[1].Y) / 2f));
        for (int i = 1; i < pts.Count - 1; i++)
        {
            PointF midPrev = new((pts[i - 1].X + pts[i].X) / 2f, (pts[i - 1].Y + pts[i].Y) / 2f);
            PointF midNext = new((pts[i].X + pts[i + 1].X) / 2f, (pts[i].Y + pts[i + 1].Y) / 2f);
            // Convert quadratic Bezier (midPrev, pts[i], midNext) into cubic Bezier for GDI+
            PointF c1 = new(midPrev.X + (2f / 3f) * (pts[i].X - midPrev.X), midPrev.Y + (2f / 3f) * (pts[i].Y - midPrev.Y));
            PointF c2 = new(midNext.X + (2f / 3f) * (pts[i].X - midNext.X), midNext.Y + (2f / 3f) * (pts[i].Y - midNext.Y));
            path.AddBezier(midPrev, c1, c2, midNext);
        }
        PointF lastMid = new((pts[^2].X + pts[^1].X) / 2f, (pts[^2].Y + pts[^1].Y) / 2f);
        path.AddLine(lastMid, pts[^1]);
        return path;
    }
}

public sealed class HighlighterAnnotation : AnnotationItem
{
    public List<Point> Points { get; } = [];

    public override void Render(Graphics g, MosaicSurfaceCache? mosaicCache, Rectangle selectionBounds, float dpiScale)
    {
        if (Points.Count == 0) return;

        Color translucent = Color.FromArgb(105, Color.R, Color.G, Color.B);
        float width = StrokeWidth * 3.8f;

        if (Points.Count == 1)
        {
            using var dotBrush = new SolidBrush(translucent);
            float r = width / 2f;
            g.FillEllipse(dotBrush, Points[0].X - r, Points[0].Y - r, width, width);
            return;
        }

        using var pen = new Pen(translucent, width)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };

        if (Points.Count == 2)
        {
            g.DrawLine(pen, Points[0], Points[1]);
            return;
        }

        using var path = BrushAnnotation.BuildSmoothPath(Points);
        g.DrawPath(pen, path);
    }
}

public sealed class MosaicAnnotation : AnnotationItem
{
    public MosaicStyle Style { get; set; }
    public List<Point> Points { get; } = [];

    public override void Render(Graphics g, MosaicSurfaceCache? mosaicCache, Rectangle selectionBounds, float dpiScale)
    {
        if (mosaicCache is null || Points.Count == 0 || selectionBounds.Width <= 0 || selectionBounds.Height <= 0)
        {
            return;
        }

        TextureBrush texBrush = mosaicCache.GetBrush(Style, selectionBounds, dpiScale);
        float diameter = StrokeWidth * 5.0f;

        if (Points.Count == 1)
        {
            float r = diameter / 2f;
            g.FillEllipse(texBrush, Points[0].X - r, Points[0].Y - r, diameter, diameter);
            return;
        }

        using var pen = new Pen(texBrush, diameter)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };

        if (Points.Count == 2)
        {
            g.DrawLine(pen, Points[0], Points[1]);
            return;
        }

        using var path = BrushAnnotation.BuildSmoothPath(Points);
        g.DrawPath(pen, path);
    }
}

public sealed class TextAnnotation : AnnotationItem
{
    public Point Location { get; set; }
    public string Text { get; set; } = string.Empty;
    public float FontSizePx { get; set; } = 18f;

    public override void Render(Graphics g, MosaicSurfaceCache? mosaicCache, Rectangle selectionBounds, float dpiScale)
    {
        if (string.IsNullOrWhiteSpace(Text)) return;

        TextRenderingHint prevHint = g.TextRenderingHint;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        try
        {
            using var font = new Font("Microsoft YaHei UI", FontSizePx, FontStyle.Bold, GraphicsUnit.Pixel);
            using var format = StringFormat.GenericTypographic;
            format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;

            // Subtle readability halo so light/dark text remains legible on any background.
            Color shadowColor = Color.GetBrightness() > 0.55f
                ? Color.FromArgb(145, 0, 0, 0)
                : Color.FromArgb(140, 255, 255, 255);

            float shadowOff = Math.Max(1f, dpiScale * 0.9f);
            using (var shadowBrush = new SolidBrush(shadowColor))
            {
                g.DrawString(Text, font, shadowBrush, Location.X + shadowOff, Location.Y + shadowOff, format);
            }

            using var textBrush = new SolidBrush(Color);
            g.DrawString(Text, font, textBrush, Location.X, Location.Y, format);
        }
        finally
        {
            g.TextRenderingHint = prevHint;
        }
    }
}

public sealed class StepNumberAnnotation : AnnotationItem
{
    public Point Center { get; set; }
    public int Number { get; set; }
    public float Radius { get; set; }

    public override void Render(Graphics g, MosaicSurfaceCache? mosaicCache, Rectangle selectionBounds, float dpiScale)
    {
        var rect = new RectangleF(Center.X - Radius, Center.Y - Radius, Radius * 2f, Radius * 2f);

        // Soft drop shadow
        using (var shadowBrush = new SolidBrush(Color.FromArgb(90, 0, 0, 0)))
        {
            g.FillEllipse(shadowBrush, rect.X, rect.Y + dpiScale, rect.Width, rect.Height);
        }

        using (var fill = new SolidBrush(Color))
        {
            g.FillEllipse(fill, rect);
        }

        using (var ring = new Pen(Color.White, Math.Max(1.5f, 1.5f * dpiScale)))
        {
            g.DrawEllipse(ring, rect);
        }

        string label = Number.ToString();
        float fontSize = label.Length >= 2 ? Radius * 0.98f : Radius * 1.18f;
        TextRenderingHint prevHint = g.TextRenderingHint;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        try
        {
            using var font = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel);
            using var sf = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center
            };
            Color fg = Color.GetBrightness() > 0.72f ? Color.FromArgb(24, 24, 26) : Color.White;
            using var fgBrush = new SolidBrush(fg);
            g.DrawString(label, font, fgBrush, rect, sf);
        }
        finally
        {
            g.TextRenderingHint = prevHint;
        }
    }
}
