using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Ch9329Kvm.Input;

/// <summary>
/// 低レベルキーボードフック。<see cref="IsCapturing"/> の間は全キーを横取りして手元の Windows に渡さない
/// （Win キーや Alt+Tab も相手 PC に送れる）。Ctrl+Alt+Del だけは OS の仕様で横取りできない。
/// </summary>
public sealed class KeyboardHook : IDisposable
{
    public delegate void KeyHandler(int vk, int scanCode, bool extended, bool down);

    const int WH_KEYBOARD_LL = 13;
    const int WM_KEYDOWN = 0x0100, WM_SYSKEYDOWN = 0x0104;
    const uint LLKHF_EXTENDED = 0x01;

    [StructLayout(LayoutKind.Sequential)]
    struct KBDLLHOOKSTRUCT
    {
        public uint vkCode, scanCode, flags, time;
        public nint dwExtraInfo;
    }

    delegate nint HookProc(int nCode, nint wParam, nint lParam);

    [DllImport("user32.dll", SetLastError = true)]
    static extern nint SetWindowsHookEx(int idHook, HookProc lpfn, nint hMod, uint dwThreadId);
    [DllImport("user32.dll")]
    static extern bool UnhookWindowsHookEx(nint hhk);
    [DllImport("user32.dll")]
    static extern nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern nint GetModuleHandle(string? name);

    readonly HookProc _proc; // GC に回収されないよう保持する
    readonly nint _hook;
    readonly KeyHandler _handler;

    /// <summary>true の間だけキーを横取りして handler に渡す。</summary>
    public bool IsCapturing { get; set; }

    public KeyboardHook(KeyHandler handler)
    {
        _handler = handler;
        _proc = Callback;
        using var module = Process.GetCurrentProcess().MainModule;
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(module?.ModuleName), 0);
        if (_hook == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public void Dispose() => UnhookWindowsHookEx(_hook);

    nint Callback(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0 && IsCapturing)
        {
            var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            bool down = wParam == WM_KEYDOWN || wParam == WM_SYSKEYDOWN;
            _handler((int)k.vkCode, (int)k.scanCode, (k.flags & LLKHF_EXTENDED) != 0, down);
            return 1; // 手元の Windows には渡さない
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }
}
