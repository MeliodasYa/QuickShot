using System.Diagnostics;
using System.Runtime.InteropServices;

namespace QuickShot;

/// <summary>
/// QQ/WeChat-style smart window & UI element detector.
/// Snapshots Z-ordered visible windows (using DWMWA_EXTENDED_FRAME_BOUNDS to exclude invisible drop shadows)
/// and Win32 child windows synchronously in ~2ms, then asynchronously enriches top visible windows with
/// COM UI Automation sub-panels (Chrome/Electron/WPF/UWP panes, toolbars, cards) without stalling launch.
/// </summary>
public sealed class WindowDetector
{
    private sealed class WindowEntry
    {
        public IntPtr Hwnd;
        public Rectangle Bounds;
        public List<Rectangle> ChildRects = [];
    }

    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const uint WsVisible = 0x10000000;
    private const uint WsExToolWindow = 0x00000080;
    private const uint WsExTransparent = 0x00000020;
    private const uint WsExLayered = 0x00080000;
    private const uint LwaAlpha = 0x00000002;
    private const int DwmwaExtendedFrameBounds = 9;
    private const int DwmwaCloaked = 14;
    private const int MinElementSize = 18;

    private readonly Rectangle _virtualBounds;
    private readonly List<WindowEntry> _windows;
    private readonly object _syncLock = new();
    private CancellationTokenSource? _uiaCts;

    private WindowDetector(Rectangle virtualBounds, List<WindowEntry> windows)
    {
        _virtualBounds = virtualBounds;
        _windows = windows;
    }

    public static WindowDetector CaptureCurrentLayout(Rectangle virtualBounds, IntPtr excludeProcessIdHint = default)
    {
        uint currentPid = (uint)Environment.ProcessId;
        var windows = new List<WindowEntry>(32);

        EnumWindows((hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd) || IsIconic(hWnd))
            {
                return true;
            }

            GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid == currentPid)
            {
                return true;
            }

            int exStyle = GetWindowLong(hWnd, GwlExStyle);
            // Skip click-through transparent overlays and hidden helper toolwindows (keep Taskbar/Tray).
            if ((exStyle & (int)WsExTransparent) != 0 && (exStyle & (int)WsExLayered) != 0)
            {
                return true;
            }

            if ((exStyle & (int)WsExLayered) != 0)
            {
                if (GetLayeredWindowAttributes(hWnd, out uint _, out byte alpha, out uint flags) &&
                    (flags & LwaAlpha) != 0 && alpha < 10)
                {
                    return true;
                }
            }

            // Skip UWP cloaked / virtual-desktop hidden windows.
            if (DwmGetWindowAttribute(hWnd, DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            {
                return true;
            }

            string className = GetWindowClassName(hWnd);
            if (className is "Progman" or "WorkerW" or "Windows.UI.Core.CoreWindow" or "EdgeUiInputTopWndClass")
            {
                // Keep Shell_TrayWnd (taskbar) and Shell_SecondaryTrayWnd, skip desktop wallpaper host.
                if (className is "Progman" or "WorkerW" or "EdgeUiInputTopWndClass")
                {
                    return true;
                }
            }

            if (!TryGetAccurateWindowRect(hWnd, out Rectangle screenRect))
            {
                return true;
            }

            Rectangle localRect = ToLocalClamped(screenRect, virtualBounds);
            if (localRect.Width < MinElementSize || localRect.Height < MinElementSize)
            {
                return true;
            }

            // Skip tiny tool windows unless they are taskbar / popups.
            if ((exStyle & (int)WsExToolWindow) != 0 &&
                !className.StartsWith("Shell_", StringComparison.OrdinalIgnoreCase) &&
                (localRect.Width < 60 || localRect.Height < 40))
            {
                return true;
            }

            var entry = new WindowEntry
            {
                Hwnd = hWnd,
                Bounds = localRect
            };

            // Enumerate classic Win32 child windows quickly.
            EnumChildWindows(hWnd, (childHwnd, _) =>
            {
                if (!IsWindowVisible(childHwnd)) return true;
                int childStyle = GetWindowLong(childHwnd, GwlStyle);
                if ((childStyle & (int)WsVisible) == 0) return true;

                if (GetWindowRect(childHwnd, out RECT cr))
                {
                    Rectangle childLocal = ToLocalClamped(cr.ToRectangle(), virtualBounds);
                    childLocal = Rectangle.Intersect(childLocal, localRect);
                    if (childLocal.Width >= MinElementSize && childLocal.Height >= MinElementSize &&
                        childLocal != localRect)
                    {
                        entry.ChildRects.Add(childLocal);
                    }
                }
                return entry.ChildRects.Count < 80;
            }, IntPtr.Zero);

            windows.Add(entry);
            return windows.Count < 48;
        }, IntPtr.Zero);

        var detector = new WindowDetector(virtualBounds, windows);
        detector.StartBackgroundUiaScan();
        return detector;
    }

    public Rectangle HitTest(Point localPoint, bool topLevelOnly, out bool isSubElement)
    {
        isSubElement = false;

        lock (_syncLock)
        {
            foreach (WindowEntry win in _windows)
            {
                if (!win.Bounds.Contains(localPoint))
                {
                    continue;
                }

                if (!topLevelOnly && win.ChildRects.Count > 0)
                {
                    Rectangle bestChild = Rectangle.Empty;
                    long bestArea = long.MaxValue;

                    foreach (Rectangle child in win.ChildRects)
                    {
                        if (!child.Contains(localPoint)) continue;
                        long area = (long)child.Width * child.Height;
                        if (area < bestArea)
                        {
                            bestArea = area;
                            bestChild = child;
                        }
                    }

                    if (!bestChild.IsEmpty)
                    {
                        isSubElement = true;
                        return bestChild;
                    }
                }

                return win.Bounds;
            }
        }

        // Fallback to the full monitor containing the cursor.
        Point screenPt = new(localPoint.X + _virtualBounds.Left, localPoint.Y + _virtualBounds.Top);
        Rectangle mon = Screen.FromPoint(screenPt).Bounds;
        return new Rectangle(
            mon.Left - _virtualBounds.Left,
            mon.Top - _virtualBounds.Top,
            mon.Width,
            mon.Height);
    }

    public void CancelBackgroundScan()
    {
        try
        {
            _uiaCts?.Cancel();
            _uiaCts?.Dispose();
            _uiaCts = null;
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }

    private void StartBackgroundUiaScan()
    {
        _uiaCts = new CancellationTokenSource();
        CancellationToken ct = _uiaCts.Token;

        // Inspect only top 4 frontmost normal windows via COM UI Automation on a background MTA thread.
        List<(WindowEntry Entry, IntPtr Hwnd)> targets;
        lock (_syncLock)
        {
            targets = _windows
                .Take(4)
                .Select(w => (w, w.Hwnd))
                .ToList();
        }

        if (targets.Count == 0) return;

        Task.Run(() =>
        {
            IntPtr uiaPtr = IntPtr.Zero;
            IntPtr walkerPtr = IntPtr.Zero;
            try
            {
                Guid clsidUia = new("ff48dba4-60ef-4201-aa87-54103eef594e"); // CUIAutomation
                Guid iidUia = new("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee");   // IUIAutomation

                int hr = CoCreateInstance(ref clsidUia, IntPtr.Zero, 1 /* CLSCTX_INPROC_SERVER */, ref iidUia, out uiaPtr);
                if (hr != 0 || uiaPtr == IntPtr.Zero) return;

                var sw = Stopwatch.StartNew();
                walkerPtr = UiaGetControlViewWalker(uiaPtr);
                if (walkerPtr == IntPtr.Zero) return;

                foreach (var (entry, hwnd) in targets)
                {
                    if (ct.IsCancellationRequested || sw.ElapsedMilliseconds > 280) break;

                    IntPtr rootElem = UiaElementFromHandle(uiaPtr, hwnd);
                    if (rootElem == IntPtr.Zero) continue;

                    var discovered = new List<Rectangle>(64);
                    try
                    {
                        WalkUiaTree(walkerPtr, rootElem, entry.Bounds, discovered, depth: 0, maxDepth: 4, maxNodes: 90, sw, ct);
                    }
                    finally
                    {
                        Marshal.Release(rootElem);
                    }

                    if (discovered.Count > 0)
                    {
                        lock (_syncLock)
                        {
                            foreach (Rectangle r in discovered)
                            {
                                if (!entry.ChildRects.Contains(r))
                                {
                                    entry.ChildRects.Add(r);
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
                // UIA enrichment is best-effort; Win32 window rects always remain available.
            }
            finally
            {
                if (walkerPtr != IntPtr.Zero) Marshal.Release(walkerPtr);
                if (uiaPtr != IntPtr.Zero) Marshal.Release(uiaPtr);
            }
        }, ct);
    }

    private void WalkUiaTree(
        IntPtr walker,
        IntPtr parentElem,
        Rectangle windowBounds,
        List<Rectangle> output,
        int depth,
        int maxDepth,
        int maxNodes,
        Stopwatch sw,
        CancellationToken ct)
    {
        if (depth >= maxDepth || output.Count >= maxNodes || ct.IsCancellationRequested || sw.ElapsedMilliseconds > 280)
        {
            return;
        }

        IntPtr child = UiaWalkerGetFirstChild(walker, parentElem);
        int siblingGuard = 0;
        while (child != IntPtr.Zero && siblingGuard++ < 40)
        {
            if (ct.IsCancellationRequested || output.Count >= maxNodes || sw.ElapsedMilliseconds > 280)
            {
                Marshal.Release(child);
                break;
            }

            if (UiaGetBoundingRect(child, out RECT br))
            {
                Rectangle local = ToLocalClamped(br.ToRectangle(), _virtualBounds);
                local = Rectangle.Intersect(local, windowBounds);
                if (local.Width >= 24 && local.Height >= 20 && local != windowBounds)
                {
                    output.Add(local);
                    if (depth + 1 < maxDepth && local.Width >= 80 && local.Height >= 50)
                    {
                        WalkUiaTree(walker, child, windowBounds, output, depth + 1, maxDepth, maxNodes, sw, ct);
                    }
                }
            }

            IntPtr next = UiaWalkerGetNextSibling(walker, child);
            Marshal.Release(child);
            child = next;
        }
    }

    // Minimal unsafe vtable calls for IUIAutomation / IUIAutomationTreeWalker / IUIAutomationElement
    // Avoids WPF dependencies while giving true Electron/Chrome/UWP sub-element snapping.
    private static unsafe IntPtr UiaElementFromHandle(IntPtr uia, IntPtr hwnd)
    {
        // IUIAutomation slot 6 = ElementFromHandle(HWND hwnd, IUIAutomationElement** element)
        void** vtbl = *(void***)uia;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, out IntPtr, int>)vtbl[6];
        return fn(uia, hwnd, out IntPtr elem) == 0 ? elem : IntPtr.Zero;
    }

    private static unsafe IntPtr UiaGetControlViewWalker(IntPtr uia)
    {
        // IUIAutomation slot 14 = get_ControlViewWalker(IUIAutomationTreeWalker** walker)
        void** vtbl = *(void***)uia;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)vtbl[14];
        return fn(uia, out IntPtr walker) == 0 ? walker : IntPtr.Zero;
    }

    private static unsafe IntPtr UiaWalkerGetFirstChild(IntPtr walker, IntPtr elem)
    {
        // IUIAutomationTreeWalker slot 4 = GetFirstChildElement(IUIAutomationElement* elem, IUIAutomationElement** first)
        void** vtbl = *(void***)walker;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, out IntPtr, int>)vtbl[4];
        return fn(walker, elem, out IntPtr child) == 0 ? child : IntPtr.Zero;
    }

    private static unsafe IntPtr UiaWalkerGetNextSibling(IntPtr walker, IntPtr elem)
    {
        // IUIAutomationTreeWalker slot 6 = GetNextSiblingElement(IUIAutomationElement* elem, IUIAutomationElement** next)
        void** vtbl = *(void***)walker;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, out IntPtr, int>)vtbl[6];
        return fn(walker, elem, out IntPtr next) == 0 ? next : IntPtr.Zero;
    }

    private static unsafe bool UiaGetBoundingRect(IntPtr elem, out RECT rect)
    {
        // IUIAutomationElement slot 43 = get_CurrentBoundingRectangle(RECT* retVal)
        // Verify offscreen first: slot 38 = get_CurrentIsOffscreen(BOOL* retVal)
        rect = default;
        void** vtbl = *(void***)elem;
        var fnOffscreen = (delegate* unmanaged[Stdcall]<IntPtr, out int, int>)vtbl[38];
        if (fnOffscreen(elem, out int isOffscreen) == 0 && isOffscreen != 0)
        {
            return false;
        }
        var fnRect = (delegate* unmanaged[Stdcall]<IntPtr, out RECT, int>)vtbl[43];
        return fnRect(elem, out rect) == 0;
    }

    private static bool TryGetAccurateWindowRect(IntPtr hWnd, out Rectangle rect)
    {
        if (DwmGetWindowAttribute(hWnd, DwmwaExtendedFrameBounds, out RECT dwmRect, Marshal.SizeOf<RECT>()) == 0)
        {
            rect = dwmRect.ToRectangle();
            if (rect.Width > 0 && rect.Height > 0) return true;
        }

        if (GetWindowRect(hWnd, out RECT winRect))
        {
            rect = winRect.ToRectangle();
            return rect.Width > 0 && rect.Height > 0;
        }

        rect = Rectangle.Empty;
        return false;
    }

    private static Rectangle ToLocalClamped(Rectangle screenRect, Rectangle virtualBounds)
    {
        int x1 = Math.Clamp(screenRect.Left - virtualBounds.Left, 0, virtualBounds.Width);
        int y1 = Math.Clamp(screenRect.Top - virtualBounds.Top, 0, virtualBounds.Height);
        int x2 = Math.Clamp(screenRect.Right - virtualBounds.Left, 0, virtualBounds.Width);
        int y2 = Math.Clamp(screenRect.Bottom - virtualBounds.Top, 0, virtualBounds.Height);
        return new Rectangle(x1, y1, Math.Max(0, x2 - x1), Math.Max(0, y2 - y1));
    }

    private static unsafe string GetWindowClassName(IntPtr hWnd)
    {
        char* buf = stackalloc char[128];
        int len = GetClassName(hWnd, buf, 128);
        return len > 0 ? new string(buf, 0, len) : string.Empty;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly Rectangle ToRectangle() => Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLayeredWindowAttributes(IntPtr hWnd, out uint pcrKey, out byte pbAlpha, out uint pdwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern unsafe int GetClassName(IntPtr hWnd, char* lpClassName, int nMaxCount);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(
        ref Guid rclsid,
        IntPtr pUnkOuter,
        uint dwClsContext,
        ref Guid riid,
        out IntPtr ppv);
}
