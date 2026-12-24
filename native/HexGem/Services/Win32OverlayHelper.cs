using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;

namespace HexGem.Services;

/// <summary>
/// Win32 helpers for overlay windows (`WS_EX_TOOLWINDOW`, `WS_EX_TRANSPARENT`,
/// `WS_EX_NOACTIVATE`, `SWP_FRAMECHANGED`, and genuine WPF `Window.Show()` initialization)
/// plus a UIPI-compatible global hotkey manager (`RegisterHotKey` on a dedicated permanent
/// `NativeWindow` that never hides with `MainWindow`, with passive `WH_KEYBOARD_LL` fallback).
/// </summary>
public static class Win32OverlayHelper
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const int SW_SHOWNOACTIVATE = 4;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x, int y, int cx, int cy,
        uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    public static void SetOverlayStyles(Window window, bool clickThrough)
    {
        ArgumentNullException.ThrowIfNull(window);

        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            hwnd = new WindowInteropHelper(window).EnsureHandle();
            if (hwnd == IntPtr.Zero) return;
        }

        int beforeEx = GetWindowLong(hwnd, GWL_EXSTYLE);
        int exStyle = beforeEx | WS_EX_TOOLWINDOW;

        if (clickThrough)
            exStyle |= WS_EX_TRANSPARENT | WS_EX_NOACTIVATE;
        else
            exStyle &= ~(WS_EX_TRANSPARENT | WS_EX_NOACTIVATE);

        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle);
        bool swpOk = SetWindowPos(
            hwnd,
            HWND_TOPMOST,
            0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_FRAMECHANGED);

        int afterEx = GetWindowLong(hwnd, GWL_EXSTYLE);
        if (beforeEx != afterEx)
        {
            DiagnosticLogger.Info("OVERLAY",
                $"SetOverlayStyles title='{window.Title}' hwnd=0x{hwnd.ToInt64():X} clickThrough={clickThrough} ex=0x{beforeEx:X8}->0x{afterEx:X8} swp={swpOk}");
        }
    }

    /// <summary>
    /// Shows a WPF overlay window without activating or stealing focus, ensuring WPF calls
    /// <see cref="Window.Show"/> so its layered visual tree and PresentationSource actually render.
    /// </summary>
    public static void ShowOverlayNoActivate(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        bool wasVisible = window.IsVisible;
        window.ShowActivated = false;
        window.Topmost = true;

        SetOverlayStyles(window, clickThrough: true);

        if (!wasVisible)
        {
            try
            {
                window.Show();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Error("OVERLAY", $"Window.Show() failed for '{window.Title}'", ex);
                return;
            }
        }

        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        SetOverlayStyles(window, clickThrough: true);
        ShowWindow(hwnd, SW_SHOWNOACTIVATE);
        SetWindowPos(
            hwnd,
            HWND_TOPMOST,
            0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_SHOWWINDOW);

        if (!wasVisible)
        {
            DiagnosticLogger.Info("OVERLAY",
                $"ShowOverlayNoActivate rendered title='{window.Title}' hwnd=0x{hwnd.ToInt64():X} wpfVisible={window.IsVisible}");
        }
    }

    public static System.Drawing.Rectangle? TryGetWindowScreenRect(Window? window)
    {
        if (window is null) return null;
        try
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out RECT wr)) return null;
            return new System.Drawing.Rectangle(
                wr.Left,
                wr.Top,
                Math.Max(0, wr.Right - wr.Left),
                Math.Max(0, wr.Bottom - wr.Top));
        }
        catch { return null; }
    }
}

public sealed class GlobalHotkeyManager : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_NOREPEAT = 0x4000;

    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;

    private const int VK_SHIFT = 0x10;
    private const int VK_CONTROL = 0x11;
    private const int VK_MENU = 0x12;
    private const uint LLKHF_INJECTED = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    public readonly struct HotkeySpec
    {
        public readonly uint VkCode;
        public readonly bool Ctrl;
        public readonly bool Alt;
        public readonly bool Shift;
        public readonly bool Win;

        public HotkeySpec(uint vkCode, bool ctrl, bool alt, bool shift, bool win)
        {
            VkCode = vkCode;
            Ctrl = ctrl;
            Alt = alt;
            Shift = shift;
            Win = win;
        }

        public uint Win32Modifiers
        {
            get
            {
                uint m = 0;
                if (Alt) m |= 0x0001;
                if (Ctrl) m |= 0x0002;
                if (Shift) m |= 0x0004;
                if (Win) m |= 0x0008;
                return m;
            }
        }

        public bool Matches(uint vk, bool ctrl, bool alt, bool shift, bool win) =>
            VkCode == vk && Ctrl == ctrl && Alt == alt && Shift == shift && Win == win;
    }

    private sealed class Registration
    {
        public int Id;
        public string SpecText = string.Empty;
        public HotkeySpec Spec;
        public Action Callback = null!;
        public bool UseHookFallback;
    }

    private sealed class HotkeyMessageWindow : WinForms.NativeWindow
    {
        private readonly GlobalHotkeyManager _owner;

        public HotkeyMessageWindow(GlobalHotkeyManager owner) => _owner = owner;

        public IntPtr EnsureHandle()
        {
            if (Handle == IntPtr.Zero)
            {
                CreateHandle(new WinForms.CreateParams
                {
                    Caption = "HaidouHotkeySink",
                    X = 0, Y = 0, Width = 0, Height = 0,
                    Parent = IntPtr.Zero
                });
            }
            return Handle;
        }

        protected override void WndProc(ref WinForms.Message m)
        {
            if (m.Msg == WM_HOTKEY)
            {
                _owner.OnWmHotkey(m.WParam.ToInt32());
                return;
            }
            base.WndProc(ref m);
        }
    }

    private readonly LowLevelKeyboardProc _hookProc;
    private readonly Dispatcher? _dispatcher;
    private readonly HotkeyMessageWindow _msgWindow;
    private readonly object _lock = new();
    private readonly List<Registration> _registrations = new();
    private readonly HashSet<uint> _pressedKeys = new();
    private IntPtr _hookHandle = IntPtr.Zero;
    private int _nextId = 1;
    private bool _disposed;

    public GlobalHotkeyManager(Dispatcher? dispatcher = null)
    {
        _dispatcher = dispatcher;
        _hookProc = HookCallback;
        _msgWindow = new HotkeyMessageWindow(this);
        try { _msgWindow.EnsureHandle(); } catch { }
    }

    public void EnsureHookInstalled()
    {
        if (_disposed || _hookHandle != IntPtr.Zero) return;
        IntPtr hMod = GetModuleHandle(null);
        _hookHandle = SetWindowsHookEx(WH_KEYBOARD_LL, _hookProc, hMod, 0);
        if (_hookHandle == IntPtr.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            DiagnosticLogger.Error("HOTKEY", $"SetWindowsHookEx(WH_KEYBOARD_LL) failed Win32Error={err}");
        }
        else
        {
            DiagnosticLogger.Info("HOTKEY", $"WH_KEYBOARD_LL fallback hook installed hHook=0x{_hookHandle.ToInt64():X}");
        }
    }

    public bool Register(string hotkey, Action callback, out string? warning)
    {
        warning = null;
        ArgumentNullException.ThrowIfNull(callback);

        if (_disposed)
        {
            warning = "热键管理器已释放";
            return false;
        }

        if (!TryParseHotkey(hotkey, out HotkeySpec spec, out string? parseError))
        {
            warning = parseError;
            return false;
        }

        lock (_lock)
        {
            for (int i = 0; i < _registrations.Count; i++)
            {
                if (_registrations[i].Spec.Matches(spec.VkCode, spec.Ctrl, spec.Alt, spec.Shift, spec.Win))
                {
                    _registrations[i].Callback = callback;
                    _registrations[i].SpecText = hotkey;
                    return true;
                }
            }

            int id = _nextId++;
            IntPtr sinkHwnd = IntPtr.Zero;
            try { sinkHwnd = _msgWindow.EnsureHandle(); } catch { }

            bool regOk = false;
            int regErr = 0;
            if (sinkHwnd != IntPtr.Zero)
            {
                regOk = RegisterHotKey(sinkHwnd, id, spec.Win32Modifiers | MOD_NOREPEAT, spec.VkCode);
                if (!regOk) regErr = Marshal.GetLastWin32Error();
            }

            if (regOk)
            {
                _registrations.Add(new Registration
                {
                    Id = id,
                    SpecText = hotkey,
                    Spec = spec,
                    Callback = callback,
                    UseHookFallback = false
                });
                DiagnosticLogger.Info("HOTKEY", $"RegisterHotKey ok '{hotkey}' id={id} sink=0x{sinkHwnd.ToInt64():X}");
                return true;
            }

            DiagnosticLogger.Warn("HOTKEY", $"RegisterHotKey failed for '{hotkey}' err={regErr}, falling back to WH_KEYBOARD_LL");
            EnsureHookInstalled();
            if (_hookHandle == IntPtr.Zero)
            {
                warning = $"热键 '{hotkey}' 注册失败（错误码 {regErr}），且钩子备选安装失败";
                return false;
            }

            _registrations.Add(new Registration
            {
                Id = id,
                SpecText = hotkey,
                Spec = spec,
                Callback = callback,
                UseHookFallback = true
            });
            return true;
        }
    }

    public void UnregisterAll()
    {
        lock (_lock)
        {
            IntPtr hwnd = _msgWindow.Handle;
            if (hwnd != IntPtr.Zero)
            {
                foreach (Registration reg in _registrations)
                {
                    if (!reg.UseHookFallback)
                    {
                        try { UnregisterHotKey(hwnd, reg.Id); } catch { }
                    }
                }
            }
            _registrations.Clear();
        }
        lock (_pressedKeys)
        {
            _pressedKeys.Clear();
        }
    }

    public static bool TryParseHotkey(string? hotkey, out uint modifiers, out uint vk, out string? error)
    {
        modifiers = 0;
        vk = 0;
        if (!TryParseHotkey(hotkey, out HotkeySpec spec, out error)) return false;
        vk = spec.VkCode;
        modifiers = spec.Win32Modifiers;
        return true;
    }

    public static bool TryParseHotkey(string? hotkey, out HotkeySpec hotkeyValue, out string? error)
    {
        hotkeyValue = default;
        error = null;

        if (string.IsNullOrWhiteSpace(hotkey))
        {
            error = "热键不能为空";
            return false;
        }

        bool ctrl = false, alt = false, shift = false, win = false;
        uint vk = 0;

        string[] parts = hotkey.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            error = "热键不能为空";
            return false;
        }

        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i];
            bool isLast = i == parts.Length - 1;
            switch (part.ToUpperInvariant())
            {
                case "CTRL":
                case "CONTROL":
                    ctrl = true;
                    break;
                case "ALT":
                    alt = true;
                    break;
                case "SHIFT":
                    shift = true;
                    break;
                case "WIN":
                case "WINDOWS":
                    win = true;
                    break;
                default:
                    if (!isLast)
                    {
                        error = $"热键 '{hotkey}' 包含无效修饰键 '{part}'";
                        return false;
                    }
                    if (!TryParseVirtualKey(part, out vk))
                    {
                        error = $"无法识别的热键 '{part}'";
                        return false;
                    }
                    break;
            }
        }

        if (vk == 0)
        {
            error = $"热键 '{hotkey}' 缺少主键";
            return false;
        }

        hotkeyValue = new HotkeySpec(vk, ctrl, alt, shift, win);
        return true;
    }

    private static bool TryParseVirtualKey(string key, out uint vk)
    {
        vk = 0;
        string upper = key.ToUpperInvariant();

        if (upper.Length >= 2 && upper[0] == 'F' &&
            int.TryParse(upper.AsSpan(1), out int fn) && fn >= 1 && fn <= 24)
        {
            vk = (uint)(0x70 + (fn - 1));
            return true;
        }

        if (upper.Length == 1)
        {
            char c = upper[0];
            if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))
            {
                vk = c;
                return true;
            }
        }

        if (upper.StartsWith("NUM", StringComparison.Ordinal) && upper.Length == 4 && char.IsDigit(upper[3]))
        {
            vk = (uint)(0x60 + (upper[3] - '0'));
            return true;
        }

        switch (upper)
        {
            case "SPACE": vk = 0x20; return true;
            case "TAB": vk = 0x09; return true;
            case "ENTER":
            case "RETURN": vk = 0x0D; return true;
            case "BACK":
            case "BACKSPACE": vk = 0x08; return true;
            case "ESC":
            case "ESCAPE": vk = 0x1B; return true;
            case "INSERT":
            case "INS": vk = 0x2D; return true;
            case "DELETE":
            case "DEL": vk = 0x2E; return true;
            case "HOME": vk = 0x24; return true;
            case "END": vk = 0x23; return true;
            case "PAGEUP":
            case "PGUP": vk = 0x21; return true;
            case "PAGEDOWN":
            case "PGDN": vk = 0x22; return true;
            case "UP": vk = 0x26; return true;
            case "DOWN": vk = 0x28; return true;
            case "LEFT": vk = 0x25; return true;
            case "RIGHT": vk = 0x27; return true;
            case "`":
            case "~":
            case "TILDE":
            case "OEM3":
            case "OEM_3": vk = 0xC0; return true;
            case "-":
            case "OEMMINUS":
            case "OEM_MINUS": vk = 0xBD; return true;
            case "=":
            case "OEMPLUS":
            case "OEM_PLUS": vk = 0xBB; return true;
            case "[":
            case "OEMOPENBRACKETS":
            case "OEM_4": vk = 0xDB; return true;
            case "]":
            case "OEMCLOSEBRACKETS":
            case "OEM_6": vk = 0xDD; return true;
            case "\\":
            case "OEMPIPE":
            case "OEM_5": vk = 0xDC; return true;
            case ";":
            case "OEMSEMICOLON":
            case "OEM_1": vk = 0xBA; return true;
            case "'":
            case "OEMQUOTES":
            case "OEM_7": vk = 0xDE; return true;
            case ",":
            case "OEMCOMMA":
            case "OEM_COMMA": vk = 0xBC; return true;
            case ".":
            case "OEMPERIOD":
            case "OEM_PERIOD": vk = 0xBE; return true;
            case "/":
            case "OEMQUESTION":
            case "OEM_2": vk = 0xBF; return true;
            default: return false;
        }
    }

    private void OnWmHotkey(int id)
    {
        Registration? reg = null;
        lock (_lock)
        {
            for (int i = 0; i < _registrations.Count; i++)
            {
                if (_registrations[i].Id == id)
                {
                    reg = _registrations[i];
                    break;
                }
            }
        }
        if (reg is not null) DispatchMatch(reg, "RegisterHotKey");
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            try
            {
                int msg = wParam.ToInt32();
                if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
                {
                    var data = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                    if ((data.flags & LLKHF_INJECTED) == 0)
                    {
                        bool isNewPress;
                        lock (_pressedKeys)
                        {
                            isNewPress = _pressedKeys.Add(data.vkCode);
                        }
                        if (isNewPress)
                            ProcessHookKeyDown(data.vkCode);
                    }
                }
                else if (msg == WM_KEYUP || msg == WM_SYSKEYUP)
                {
                    var data = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                    lock (_pressedKeys)
                    {
                        _pressedKeys.Remove(data.vkCode);
                    }
                }
            }
            catch { }
        }

        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private void ProcessHookKeyDown(uint vk)
    {
        bool ctrl = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
        bool alt = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
        bool shift = (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;
        bool win = (GetAsyncKeyState(0x5B) & 0x8000) != 0 || (GetAsyncKeyState(0x5C) & 0x8000) != 0;

        Registration? reg = null;
        lock (_lock)
        {
            for (int i = 0; i < _registrations.Count; i++)
            {
                if (_registrations[i].UseHookFallback &&
                    _registrations[i].Spec.Matches(vk, ctrl, alt, shift, win))
                {
                    reg = _registrations[i];
                    break;
                }
            }
        }

        if (reg is not null) DispatchMatch(reg, "WH_KEYBOARD_LL");
    }

    private void DispatchMatch(Registration reg, string via)
    {
        try
        {
            Action fire = () =>
            {
                DiagnosticLogger.Info("HOTKEY", $"Fired '{reg.SpecText}' via {via}");
                reg.Callback();
            };

            if (_dispatcher is not null && !_dispatcher.HasShutdownStarted)
                _dispatcher.BeginInvoke(DispatcherPriority.Normal, fire);
            else
                ThreadPool.QueueUserWorkItem(_ => fire());
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        UnregisterAll();

        if (_hookHandle != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }

        try { _msgWindow.DestroyHandle(); } catch { }
    }
}
