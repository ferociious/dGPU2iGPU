using System.Runtime.InteropServices;
using dGPU2iGPU.Core;

namespace dGPU2iGPU.Desktop.Platform;

/// <summary>
/// Registers a system-wide Win32 hotkey on a dedicated background message loop so
/// Avalonia can receive global hotkeys on Windows without WinForms.
/// </summary>
public sealed class WindowsGlobalHotkey : IDisposable
{
    private const int HotkeyId = 1;
    private const uint WmHotkey = 0x0312;
    private const uint WmQuit = 0x0012;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint ModNoRepeat = 0x4000;

    private readonly Thread _thread;
    private readonly ISwitchLog _log;
    private uint _threadId;
    private bool _disposed;

    public event Action? Pressed;

    public WindowsGlobalHotkey(HotkeySpec spec, ISwitchLog? log = null)
    {
        _log = log ?? NullSwitchLog.Instance;
        if (!OperatingSystem.IsWindows())
        {
            _thread = null!;
            return;
        }

        _thread = new Thread(() => RunLoop(spec))
        {
            IsBackground = true,
            Name = "dGPU2iGPU-HotkeyLoop",
        };
        _thread.Start();
    }

    private void RunLoop(HotkeySpec spec)
    {
        _threadId = GetCurrentThreadId();
        // Force creation of this thread's Win32 message queue before RegisterHotKey.
        PeekMessage(out _, IntPtr.Zero, 0, 0, 0);

        var mods = ModNoRepeat;
        if (spec.Ctrl) mods |= ModControl;
        if (spec.Alt) mods |= ModAlt;
        if (spec.Shift) mods |= ModShift;
        if (spec.Win) mods |= ModWin;

        var vk = ToVirtualKey(spec.Key);
        if (!RegisterHotKey(IntPtr.Zero, HotkeyId, mods, vk))
        {
            var err = Marshal.GetLastWin32Error();
            _log.Warn($"Failed to register global hotkey '{spec}' (vk=0x{vk:X}, mods=0x{mods:X}, Win32Error={err}).");
            return;
        }

        _log.Info($"Global hotkey registered: {spec} (vk=0x{vk:X}, mods=0x{mods:X}).");

        try
        {
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.message == WmHotkey && msg.wParam.ToInt32() == HotkeyId)
                {
                    Pressed?.Invoke();
                }
            }
        }
        finally
        {
            UnregisterHotKey(IntPtr.Zero, HotkeyId);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (OperatingSystem.IsWindows() && _threadId != 0)
        {
            PostThreadMessage(_threadId, WmQuit, IntPtr.Zero, IntPtr.Zero);
        }
    }

    private static uint ToVirtualKey(string key)
    {
        if (key.Length == 1)
        {
            var ch = char.ToUpperInvariant(key[0]);
            if (ch is >= 'A' and <= 'Z' or >= '0' and <= '9') return ch;
        }

        if (key.StartsWith("F", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(key[1..], out var fNum) && fNum is >= 1 and <= 24)
        {
            return (uint)(0x6F + fNum);
        }

        return 0x47; // 'G' fallback
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out Msg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool PeekMessage(out Msg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);
}
