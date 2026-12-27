using System.Runtime.InteropServices;

namespace QuickShot;

/// <summary>
/// Registers the global screenshot hotkey (default Alt+A) with two priority modes:
///
/// 1. Low-priority yield mode (YieldToOtherApps = true, DEFAULT):
///    - NEVER squats on RegisterHotKey persistently, so WeChat / QQ / other apps can freely
///      register Alt+A whether they start BEFORE or AFTER QuickShot.
///    - Listens via a minimal WH_KEYBOARD_LL hook. On keypress, runs a ~0.1ms RegisterHotKey probe:
///      • If another app (e.g. WeChat / QQ) currently owns the hotkey (ERROR 1409), QuickShot
///        immediately passes the key through untouched so WeChat / QQ keeps top priority.
///      • If NO other app owns the hotkey (e.g. WeChat & QQ are closed), QuickShot seamlessly
///        steps in as the fallback screenshot tool.
///
/// 2. Takeover mode (YieldToOtherApps = false):
///    - Registers via RegisterHotKey first; if occupied, takes over via WH_KEYBOARD_LL.
/// </summary>
public sealed class GlobalHotkeyManager : NativeWindow, IDisposable
{
    private const int HotkeyId = 0x5153; // "QS"
    private const int ProbeHotkeyId = 0x5154;
    private const int WmHotkey = 0x0312;
    private const int WmAppHotkey = 0x8001;
    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;
    private const uint LlkhfInjected = 0x10;
    private const uint LlkhfAltDown = 0x20;

    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModNoRepeat = 0x4000;

    private const int VkControl = 0x11;
    private const int VkShift = 0x10;
    private const int VkMenu = 0x12;
    private const int VkLWin = 0x5B;
    private const int VkRWin = 0x5C;
    private const int VkA = 0x41;
    private const int VkF1 = 0x70;
    private const int VkSnapshot = 0x2C;
    private const byte VkMenuMask = 0xE8; // Unassigned VK used to suppress Alt-release menu bar activation
    private const uint KeyEventfKeyUp = 0x0002;

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        public uint VkCode;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public UIntPtr DwExtraInfo;
    }

    private readonly Action _onTriggered;
    private readonly Func<bool> _shouldSuppressTrigger;
    private readonly LowLevelKeyboardProc _hookProcDelegate;

    private HotkeyPreset _currentPreset = HotkeyPreset.AltA;
    private bool _yieldToOtherApps = true;
    private bool _isRegisteredViaApi;
    private IntPtr _hookHandle = IntPtr.Zero;
    private bool _targetKeyConsumed;
    private bool _disposed;

    public HotkeyPreset CurrentPreset => _currentPreset;
    public bool YieldToOtherApps => _yieldToOtherApps;
    public bool IsActive => _isRegisteredViaApi || _hookHandle != IntPtr.Zero;
    public bool IsUsingLowLevelHook => _hookHandle != IntPtr.Zero;

    public GlobalHotkeyManager(Action onTriggered, Func<bool> shouldSuppressTrigger)
    {
        _onTriggered = onTriggered;
        _shouldSuppressTrigger = shouldSuppressTrigger;
        _hookProcDelegate = LowLevelHookCallback;

        CreateHandle(new CreateParams
        {
            Caption = "QuickShot_HotkeySink"
        });
    }

    public static string GetDisplayLabel(HotkeyPreset preset) => preset switch
    {
        HotkeyPreset.AltA => "Alt + A",
        HotkeyPreset.CtrlAltA => "Ctrl + Alt + A",
        HotkeyPreset.F1 => "F1",
        HotkeyPreset.PrintScreen => "PrintScreen",
        _ => "Alt + A"
    };

    public bool Register(HotkeyPreset preset, bool yieldToOtherApps, out bool usedFallbackHook, out int win32Error)
    {
        UnregisterAll();
        _currentPreset = preset;
        _yieldToOtherApps = yieldToOtherApps;
        usedFallbackHook = false;
        win32Error = 0;

        if (yieldToOtherApps)
        {
            // Do NOT squat on RegisterHotKey so WeChat / QQ can always register the shortcut freely
            // regardless of launch order. Use a non-blocking low-level listener that checks ownership live.
            IntPtr modHandle = GetModuleHandle(null);
            _hookHandle = SetWindowsHookEx(WhKeyboardLl, _hookProcDelegate, modHandle, 0);
            if (_hookHandle != IntPtr.Zero)
            {
                usedFallbackHook = true;
                return true;
            }

            win32Error = Marshal.GetLastWin32Error();
            return false;
        }

        (uint modifiers, uint vk) = GetWin32Binding(preset);

        if (RegisterHotKey(Handle, HotkeyId, modifiers | ModNoRepeat, vk))
        {
            _isRegisteredViaApi = true;
            return true;
        }

        win32Error = Marshal.GetLastWin32Error();

        // Takeover mode fallback when another application already owns the hotkey.
        IntPtr moduleHandle = GetModuleHandle(null);
        _hookHandle = SetWindowsHookEx(WhKeyboardLl, _hookProcDelegate, moduleHandle, 0);
        if (_hookHandle != IntPtr.Zero)
        {
            usedFallbackHook = true;
            return true;
        }

        win32Error = Marshal.GetLastWin32Error();
        return false;
    }

    /// <summary>
    /// Live ~0.1ms probe checking whether another application (e.g. WeChat / QQ) currently owns the hotkey.
    /// </summary>
    public bool IsOwnedByAnotherApp() => IsHotkeyOwnedByAnotherApp(_currentPreset);

    public static bool IsHotkeyOwnedByAnotherApp(HotkeyPreset preset)
    {
        (uint modifiers, uint vk) = GetWin32Binding(preset);
        bool free = RegisterHotKey(IntPtr.Zero, ProbeHotkeyId, modifiers | ModNoRepeat, vk);
        if (free)
        {
            UnregisterHotKey(IntPtr.Zero, ProbeHotkeyId);
            return false;
        }
        return true;
    }

    public void UnregisterAll()
    {
        if (_isRegisteredViaApi && Handle != IntPtr.Zero)
        {
            UnregisterHotKey(Handle, HotkeyId);
            _isRegisteredViaApi = false;
        }

        if (_hookHandle != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }

        _targetKeyConsumed = false;
    }

    protected override void WndProc(ref Message m)
    {
        if ((m.Msg == WmHotkey && m.WParam.ToInt32() == HotkeyId) || m.Msg == WmAppHotkey)
        {
            if (!_shouldSuppressTrigger())
            {
                _onTriggered();
            }
            return;
        }

        base.WndProc(ref m);
    }

    private IntPtr LowLevelHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            var info = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);

            if ((info.Flags & LlkhfInjected) == 0)
            {
                int targetVk = GetTargetVk(_currentPreset);
                if (info.VkCode == (uint)targetVk)
                {
                    if (msg is WmKeyDown or WmSysKeyDown)
                    {
                        if (MatchesModifiers(_currentPreset, info.Flags))
                        {
                            // In low-priority yield mode, if WeChat / QQ / another app owns this hotkey,
                            // pass the keystroke straight through without swallowing or opening QuickShot.
                            if (_yieldToOtherApps && IsHotkeyOwnedByAnotherApp(_currentPreset))
                            {
                                _targetKeyConsumed = false;
                                return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
                            }

                            if (!_targetKeyConsumed)
                            {
                                _targetKeyConsumed = true;
                                if (_currentPreset is HotkeyPreset.AltA or HotkeyPreset.CtrlAltA)
                                {
                                    // Mask Alt release so the foreground app's menu bar is never activated.
                                    keybd_event(VkMenuMask, 0, 0, UIntPtr.Zero);
                                    keybd_event(VkMenuMask, 0, KeyEventfKeyUp, UIntPtr.Zero);
                                }
                                if (!_shouldSuppressTrigger())
                                {
                                    PostMessage(Handle, WmAppHotkey, IntPtr.Zero, IntPtr.Zero);
                                }
                            }
                            return (IntPtr)1;
                        }
                    }
                    else if (msg is WmKeyUp or WmSysKeyUp)
                    {
                        if (_targetKeyConsumed)
                        {
                            _targetKeyConsumed = false;
                            return (IntPtr)1;
                        }
                    }
                }
            }
        }

        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private static (uint Modifiers, uint Vk) GetWin32Binding(HotkeyPreset preset) => preset switch
    {
        HotkeyPreset.AltA => (ModAlt, VkA),
        HotkeyPreset.CtrlAltA => (ModControl | ModAlt, VkA),
        HotkeyPreset.F1 => (0, VkF1),
        HotkeyPreset.PrintScreen => (0, VkSnapshot),
        _ => (ModAlt, VkA)
    };

    private static int GetTargetVk(HotkeyPreset preset) => preset switch
    {
        HotkeyPreset.AltA => VkA,
        HotkeyPreset.CtrlAltA => VkA,
        HotkeyPreset.F1 => VkF1,
        HotkeyPreset.PrintScreen => VkSnapshot,
        _ => VkA
    };

    private static bool IsKeyDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private static bool MatchesModifiers(HotkeyPreset preset, uint flags)
    {
        bool alt = (flags & LlkhfAltDown) != 0 || IsKeyDown(VkMenu);
        bool ctrl = IsKeyDown(VkControl);
        bool shift = IsKeyDown(VkShift);
        bool win = IsKeyDown(VkLWin) || IsKeyDown(VkRWin);

        return preset switch
        {
            HotkeyPreset.AltA => alt && !ctrl && !shift && !win,
            HotkeyPreset.CtrlAltA => alt && ctrl && !shift && !win,
            HotkeyPreset.F1 => !alt && !ctrl && !shift && !win,
            HotkeyPreset.PrintScreen => !alt && !ctrl && !shift && !win,
            _ => false
        };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        UnregisterAll();
        if (Handle != IntPtr.Zero)
        {
            DestroyHandle();
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);
}
