using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

// Recent Windows 11 builds launch Explorer directly for Win+E, bypassing the folder verb.
[SupportedOSPlatform("windows")]
internal static class WinEShortcut
{
    private const int E = 0x45, LeftWin = 0x5B, RightWin = 0x5C, Shift = 0x10, Ctrl = 0x11, Alt = 0x12;
    private const int KeyboardLowLevel = 13, KeyUp = 0x80;
    private static bool _held;
    private static Action _open = null!;

    internal static void Run(Action open)
    {
        using var stop = new EventWaitHandle(false, EventResetMode.ManualReset, "SplitPersonality.WinE.Stop", out var first);
        if (!first) return;
        using var shell = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Directory\shell");
        if (shell?.GetValue("") as string != "SplitPersonality") return;
        using var command = shell.OpenSubKey(@"SplitPersonality\command");
        if (!string.Equals(command?.GetValue("") as string, $"\"{Environment.ProcessPath}\" \"%1\"", StringComparison.OrdinalIgnoreCase)) return;

        _open = open;
        Hook callback = Shortcut;
        var hook = SetWindowsHookExW(KeyboardLowLevel, callback, GetModuleHandleW(0), 0);
        if (hook == 0) return;
        try
        {
            var handle = stop.SafeWaitHandle.DangerousGetHandle();
            // The hook runs on this thread. Keep pumping messages even while SP starts.
            while (MsgWaitForMultipleObjects(1, ref handle, false, uint.MaxValue, 0x04FF) == 1)
                while (PeekMessageW(out var msg, 0, 0, 0, 1))
                    if (msg.Id == 0x12) return; // WM_QUIT
        }
        finally
        {
            UnhookWindowsHookEx(hook);
            GC.KeepAlive(callback);
        }
    }

    private static nint Shortcut(int code, nint message, nint data)
    {
        if (code < 0 || Marshal.ReadInt32(data) != E) return CallNextHookEx(0, code, message, data);
        var released = (Marshal.ReadInt32(data, 8) & KeyUp) != 0;
        if (_held)
        {
            if (released) _held = false;
            return 1;
        }
        if (released || (GetAsyncKeyState(LeftWin) >= 0 && GetAsyncKeyState(RightWin) >= 0) ||
            GetAsyncKeyState(Shift) < 0 || GetAsyncKeyState(Ctrl) < 0 || GetAsyncKeyState(Alt) < 0)
            return CallNextHookEx(0, code, message, data);

        _held = true;
        // Without a second key Windows treats releasing Win as a request for the Start menu.
        keybd_event(0xE8, 0, 0, 0);
        keybd_event(0xE8, 0, 2, 0);
        _ = Task.Run(_open);
        return 1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nint WParam, LParam;
        public uint Time, X, Y, Private;
    }

    private delegate nint Hook(int code, nint message, nint data);
    [DllImport("kernel32.dll")] private static extern nint GetModuleHandleW(nint name);
    [DllImport("user32.dll")] private static extern nint SetWindowsHookExW(int type, Hook callback, nint module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, nuint extra);
    [DllImport("user32.dll")] private static extern uint MsgWaitForMultipleObjects(uint count, ref nint handle, bool all, uint timeout, uint mask);
    [DllImport("user32.dll")] private static extern bool PeekMessageW(out Message msg, nint window, uint first, uint last, uint remove);
}
