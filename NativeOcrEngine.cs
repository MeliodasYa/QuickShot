using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace QuickShot;

public sealed record OcrRecognitionResult(
    string Text,
    IReadOnlyList<string> Lines,
    long ElapsedMs,
    string? ErrorMessage = null);

/// <summary>
/// Zero-dependency, in-process Windows 10/11 native WinRT OCR engine (Windows.Media.Ocr.OcrEngine).
/// Runs completely offline (~60-150ms), supports Chinese + English natively without external DLL bloat,
/// and applies small-text upscaling + smart CJK spacing cleanup matching QQ/WeChat OCR output.
/// </summary>
public static class NativeOcrEngine
{
    private static readonly Guid IidBufferFactory = new("71af914d-c10f-484b-bc50-14bc623b3a27");
    private static readonly Guid IidBuffer = new("905a0fe0-bc53-11df-8c49-001e4fc686da");
    private static readonly Guid IidBufferByteAccess = new("905a0fef-bc53-11df-8c49-001e4fc686da");
    private static readonly Guid IidSoftwareBitmapStatics = new("df0385db-672f-4a9d-806e-c2442f343e86");
    private static readonly Guid IidOcrEngineStatics = new("5bffa85a-3384-3540-9940-699120d428a8");
    private static readonly Guid IidAsyncInfo = new("00000036-0000-0000-c000-000000000046");
    private static readonly Guid IidClosable = new("30d5a829-7fa4-4026-83bb-d75bae4ea99e");

    private const int BitmapPixelFormatBgra8 = 87;
    private const int BitmapAlphaModePremultiplied = 0;

    public static Task<OcrRecognitionResult> RecognizeAsync(Bitmap sourceBitmap)
    {
        // Clone immediately so caller can safely dispose/mutate its copy.
        Bitmap workingCopy = (Bitmap)sourceBitmap.Clone();
        return Task.Run(() =>
        {
            using (workingCopy)
            {
                return RecognizeCore(workingCopy);
            }
        });
    }

    private static unsafe OcrRecognitionResult RecognizeCore(Bitmap input)
    {
        var sw = Stopwatch.StartNew();
        bool roInitSucceeded = false;

        IntPtr bufFactory = IntPtr.Zero;
        IntPtr iBuffer = IntPtr.Zero;
        IntPtr byteAccess = IntPtr.Zero;
        IntPtr sbStatics = IntPtr.Zero;
        IntPtr softwareBitmap = IntPtr.Zero;
        IntPtr ocrStatics = IntPtr.Zero;
        IntPtr ocrEngine = IntPtr.Zero;
        IntPtr asyncOp = IntPtr.Zero;
        IntPtr asyncInfo = IntPtr.Zero;
        IntPtr ocrResult = IntPtr.Zero;
        IntPtr linesView = IntPtr.Zero;

        try
        {
            int roHr = RoInitialize(1 /* RO_INIT_MULTITHREADED */);
            if (roHr == 0) roInitSucceeded = true;

            using Bitmap prepared = PrepareBitmapForOcr(input);
            int w = prepared.Width;
            int h = prepared.Height;
            uint byteCount = (uint)(w * h * 4);

            // 1. Create Windows.Storage.Streams.Buffer
            bufFactory = GetActivationFactory("Windows.Storage.Streams.Buffer", IidBufferFactory);
            {
                void** vtbl = *(void***)bufFactory;
                var createBuf = (delegate* unmanaged[Stdcall]<IntPtr, uint, out IntPtr, int>)vtbl[6];
                ThrowIfFailed(createBuf(bufFactory, byteCount, out iBuffer), "Buffer.Create");
            }

            // Set Buffer.Length = byteCount
            {
                void** vtbl = *(void***)iBuffer;
                var putLen = (delegate* unmanaged[Stdcall]<IntPtr, uint, int>)vtbl[8];
                ThrowIfFailed(putLen(iBuffer, byteCount), "IBuffer.put_Length");
            }

            // Copy BGRA8 pixels directly into IBufferByteAccess
            Guid iidBba = IidBufferByteAccess;
            ThrowIfFailed(Marshal.QueryInterface(iBuffer, in iidBba, out byteAccess), "QI IBufferByteAccess");
            byte* dstBytes;
            {
                void** vtbl = *(void***)byteAccess;
                var getBuf = (delegate* unmanaged[Stdcall]<IntPtr, out byte*, int>)vtbl[3];
                ThrowIfFailed(getBuf(byteAccess, out dstBytes), "IBufferByteAccess.Buffer");
            }

            BitmapData bmpData = prepared.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                byte* srcBase = (byte*)bmpData.Scan0;
                int srcStride = bmpData.Stride;
                int rowBytes = w * 4;
                for (int y = 0; y < h; y++)
                {
                    Buffer.MemoryCopy(srcBase + y * srcStride, dstBytes + y * rowBytes, rowBytes, rowBytes);
                }
            }
            finally
            {
                prepared.UnlockBits(bmpData);
            }

            // 2. Create SoftwareBitmap via ISoftwareBitmapStatics.CreateCopyWithAlphaFromBuffer (slot 10)
            sbStatics = GetActivationFactory("Windows.Graphics.Imaging.SoftwareBitmap", IidSoftwareBitmapStatics);
            {
                void** vtbl = *(void***)sbStatics;
                var createSb = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, int, int, int, out IntPtr, int>)vtbl[10];
                ThrowIfFailed(
                    createSb(sbStatics, iBuffer, BitmapPixelFormatBgra8, w, h, BitmapAlphaModePremultiplied, out softwareBitmap),
                    "SoftwareBitmap.CreateCopyWithAlphaFromBuffer");
            }

            // 3. Create OcrEngine (user profile languages first, then first available recognizer language)
            ocrStatics = GetActivationFactory("Windows.Media.Ocr.OcrEngine", IidOcrEngineStatics);
            {
                void** vtbl = *(void***)ocrStatics;
                var tryUserLang = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)vtbl[10];
                ThrowIfFailed(tryUserLang(ocrStatics, out ocrEngine), "OcrEngine.TryCreateFromUserProfileLanguages");

                if (ocrEngine == IntPtr.Zero)
                {
                    ocrEngine = TryCreateFromFirstAvailableLanguage(ocrStatics);
                }
            }

            if (ocrEngine == IntPtr.Zero)
            {
                return new OcrRecognitionResult(
                    string.Empty,
                    Array.Empty<string>(),
                    sw.ElapsedMilliseconds,
                    "当前 Windows 系统未安装可用的离线 OCR 语言包，请在 Windows 设置 -> 时间和语言 -> 语言 中添加中文或英文语言包。");
            }

            // 4. Call IOcrEngine.RecognizeAsync(softwareBitmap) -> slot 6
            {
                void** vtbl = *(void***)ocrEngine;
                var recognizeAsync = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, out IntPtr, int>)vtbl[6];
                ThrowIfFailed(recognizeAsync(ocrEngine, softwareBitmap, out asyncOp), "OcrEngine.RecognizeAsync");
            }

            // 5. Wait for IAsyncInfo completion (poll every 5ms; typically completes in 50-120ms)
            Guid iidAi = IidAsyncInfo;
            ThrowIfFailed(Marshal.QueryInterface(asyncOp, in iidAi, out asyncInfo), "QI IAsyncInfo");
            int status = 0;
            {
                void** vtbl = *(void***)asyncInfo;
                var getStatus = (delegate* unmanaged[Stdcall]<IntPtr, out int, int>)vtbl[7];
                var waitSw = Stopwatch.StartNew();
                while (waitSw.ElapsedMilliseconds < 15000)
                {
                    ThrowIfFailed(getStatus(asyncInfo, out status), "IAsyncInfo.get_Status");
                    if (status != 0) break;
                    Thread.Sleep(5);
                }
            }

            if (status != 1) // AsyncStatus.Completed = 1
            {
                return new OcrRecognitionResult(
                    string.Empty,
                    Array.Empty<string>(),
                    sw.ElapsedMilliseconds,
                    $"文字识别未完成（状态码 {status}）。");
            }

            // 6. IAsyncOperation<OcrResult>.GetResults -> slot 8
            {
                void** vtbl = *(void***)asyncOp;
                var getResults = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)vtbl[8];
                ThrowIfFailed(getResults(asyncOp, out ocrResult), "IAsyncOperation.GetResults");
            }

            // 7. Extract lines cleanly via IOcrResult.get_Lines -> slot 6
            var lines = new List<string>();
            {
                void** vtbl = *(void***)ocrResult;
                var getLines = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)vtbl[6];
                ThrowIfFailed(getLines(ocrResult, out linesView), "IOcrResult.get_Lines");

                void** vecVtbl = *(void***)linesView;
                var getAt = (delegate* unmanaged[Stdcall]<IntPtr, uint, out IntPtr, int>)vecVtbl[6];
                var getSize = (delegate* unmanaged[Stdcall]<IntPtr, out uint, int>)vecVtbl[7];

                ThrowIfFailed(getSize(linesView, out uint count), "IVectorView.get_Size");
                for (uint i = 0; i < count; i++)
                {
                    IntPtr linePtr = IntPtr.Zero;
                    IntPtr hstr = IntPtr.Zero;
                    try
                    {
                        ThrowIfFailed(getAt(linesView, i, out linePtr), "IVectorView.GetAt");
                        void** lineVtbl = *(void***)linePtr;
                        var getLineText = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)lineVtbl[7];
                        ThrowIfFailed(getLineText(linePtr, out hstr), "IOcrLine.get_Text");

                        string rawLine = ReadHString(hstr);
                        string cleaned = CleanCjkSpaces(rawLine).Trim();
                        if (!string.IsNullOrEmpty(cleaned))
                        {
                            lines.Add(cleaned);
                        }
                    }
                    finally
                    {
                        if (hstr != IntPtr.Zero) WindowsDeleteString(hstr);
                        if (linePtr != IntPtr.Zero) Marshal.Release(linePtr);
                    }
                }
            }

            string fullText = string.Join(Environment.NewLine, lines);
            return new OcrRecognitionResult(fullText, lines, sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            return new OcrRecognitionResult(string.Empty, Array.Empty<string>(), sw.ElapsedMilliseconds, $"离线 OCR 调用异常：{ex.Message}");
        }
        finally
        {
            CloseIfClosable(softwareBitmap);
            CloseIfClosable(asyncInfo);

            ReleaseCom(linesView);
            ReleaseCom(ocrResult);
            ReleaseCom(asyncInfo);
            ReleaseCom(asyncOp);
            ReleaseCom(ocrEngine);
            ReleaseCom(ocrStatics);
            ReleaseCom(softwareBitmap);
            ReleaseCom(sbStatics);
            ReleaseCom(byteAccess);
            ReleaseCom(iBuffer);
            ReleaseCom(bufFactory);

            if (roInitSucceeded)
            {
                RoUninitialize();
            }
        }
    }

    private static unsafe IntPtr TryCreateFromFirstAvailableLanguage(IntPtr ocrStatics)
    {
        IntPtr langView = IntPtr.Zero;
        IntPtr firstLang = IntPtr.Zero;
        try
        {
            void** vtbl = *(void***)ocrStatics;
            var getLangs = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)vtbl[7];
            if (getLangs(ocrStatics, out langView) != 0 || langView == IntPtr.Zero) return IntPtr.Zero;

            void** vecVtbl = *(void***)langView;
            var getSize = (delegate* unmanaged[Stdcall]<IntPtr, out uint, int>)vecVtbl[7];
            if (getSize(langView, out uint count) != 0 || count == 0) return IntPtr.Zero;

            var getAt = (delegate* unmanaged[Stdcall]<IntPtr, uint, out IntPtr, int>)vecVtbl[6];
            if (getAt(langView, 0, out firstLang) != 0 || firstLang == IntPtr.Zero) return IntPtr.Zero;

            var tryCreate = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, out IntPtr, int>)vtbl[9];
            return tryCreate(ocrStatics, firstLang, out IntPtr engine) == 0 ? engine : IntPtr.Zero;
        }
        finally
        {
            ReleaseCom(firstLang);
            ReleaseCom(langView);
        }
    }

    /// <summary>
    /// Upscales tiny captures (e.g. single lines / small UI text) 2x with Bicubic interpolation
    /// and adds quiet border padding so Windows OCR achieves dramatically higher accuracy.
    /// </summary>
    private static Bitmap PrepareBitmapForOcr(Bitmap source)
    {
        int scale = (source.Width < 420 || source.Height < 140) ? 2 : 1;
        // Clamp to Windows OCR max dimension (typically 2600px)
        const int maxDim = 2500;
        int targetW = source.Width * scale;
        int targetH = source.Height * scale;
        if (targetW > maxDim || targetH > maxDim)
        {
            double ratio = Math.Min((double)maxDim / source.Width, (double)maxDim / source.Height);
            targetW = Math.Max(1, (int)Math.Round(source.Width * ratio));
            targetH = Math.Max(1, (int)Math.Round(source.Height * ratio));
        }

        int pad = scale == 2 ? 16 : 8;
        var output = new Bitmap(targetW + pad * 2, targetH + pad * 2, PixelFormat.Format32bppPArgb);
        using (Graphics g = Graphics.FromImage(output))
        {
            // Fill padding with the corner pixel color so edge text doesn't get a hard artificial border.
            Color edgeColor = source.GetPixel(0, 0);
            g.Clear(Color.FromArgb(255, edgeColor.R, edgeColor.G, edgeColor.B));
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(source, new Rectangle(pad, pad, targetW, targetH));
        }
        return output;
    }

    /// <summary>
    /// Removes spurious spaces that Windows zh-Hans-CN OCR inserts between CJK characters
    /// while keeping legitimate spaces between Latin words and numbers.
    /// </summary>
    private static string CleanCjkSpaces(string input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;

        var sb = new StringBuilder(input.Length);
        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (c == ' ' && sb.Length > 0 && i + 1 < input.Length)
            {
                char prev = sb[^1];
                char next = input[i + 1];
                if (IsCjkOrFullWidthPunct(prev) && IsCjkOrFullWidthPunct(next))
                {
                    continue;
                }
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static bool IsCjkOrFullWidthPunct(char ch) =>
        (ch >= '\u4E00' && ch <= '\u9FFF') ||
        (ch >= '\u3400' && ch <= '\u4DBF') ||
        (ch >= '\u3000' && ch <= '\u303F') ||
        (ch >= '\uFF00' && ch <= '\uFFEF') ||
        ch is '，' or '。' or '、' or '；' or '：' or '？' or '！' or '（' or '）' or '《' or '》' or '“' or '”' or '【' or '】';

    private static IntPtr GetActivationFactory(string activatableClassId, Guid iid)
    {
        IntPtr hstr = IntPtr.Zero;
        try
        {
            ThrowIfFailed(WindowsCreateString(activatableClassId, (uint)activatableClassId.Length, out hstr), "WindowsCreateString");
            Guid localIid = iid;
            ThrowIfFailed(RoGetActivationFactory(hstr, ref localIid, out IntPtr factory), $"RoGetActivationFactory({activatableClassId})");
            return factory;
        }
        finally
        {
            if (hstr != IntPtr.Zero) WindowsDeleteString(hstr);
        }
    }

    private static unsafe string ReadHString(IntPtr hstr)
    {
        if (hstr == IntPtr.Zero) return string.Empty;
        char* ptr = WindowsGetStringRawBuffer(hstr, out uint length);
        return ptr is null || length == 0 ? string.Empty : new string(ptr, 0, (int)length);
    }

    private static unsafe void CloseIfClosable(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return;
        Guid iid = IidClosable;
        if (Marshal.QueryInterface(ptr, in iid, out IntPtr closable) == 0 && closable != IntPtr.Zero)
        {
            try
            {
                void** vtbl = *(void***)closable;
                var closeFn = (delegate* unmanaged[Stdcall]<IntPtr, int>)vtbl[6];
                closeFn(closable);
            }
            finally
            {
                Marshal.Release(closable);
            }
        }
    }

    private static void ReleaseCom(IntPtr ptr)
    {
        if (ptr != IntPtr.Zero)
        {
            Marshal.Release(ptr);
        }
    }

    private static void ThrowIfFailed(int hr, string context)
    {
        if (hr < 0)
        {
            throw new COMException($"{context} 失败 (0x{hr:X8})", hr);
        }
    }

    [DllImport("combase.dll")]
    private static extern int RoInitialize(int initType);

    [DllImport("combase.dll")]
    private static extern void RoUninitialize();

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string sourceString, uint length, out IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern unsafe char* WindowsGetStringRawBuffer(IntPtr hstring, out uint length);

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);
}
