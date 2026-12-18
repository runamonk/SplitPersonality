#if WINDOWS
using System.Runtime.InteropServices;
using SplitPersonality.Core;
using Windows.UI.Notifications;
using Windows.UI.Shell;

namespace SplitPersonality;

internal static class TaskbarPin
{
    private static bool _pending;

    internal static async Task<bool> Request(string path, IntPtr owner)
    {
        if (_pending) throw new InvalidOperationException("A taskbar pin request is already open.");
        _pending = true;
        string? created = null;
        var pinned = false;
        try
        {
            var source = Shortcuts.TaskbarSource(path);
            if (!File.Exists(source) && !Directory.Exists(source))
                throw new IOException($"Can't find {source}.");
            var id = Shortcuts.TaskbarId(source);
            if (!Registered(id))
            {
                var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                if (programs.Length == 0) throw new IOException("Can't find your Start menu.");
                var folder = Directory.CreateDirectory(Path.Combine(programs, "Split Personality"));
                created = Shortcuts.Create(source, folder.FullName, taskbar: true);
                // Start indexes shortcuts asynchronously.
                for (var i = 0; !Registered(id); i++)
                {
                    if (i == 40) throw new IOException("Windows didn't register the shortcut in Start.");
                    await Task.Delay(250);
                }
            }
            if (owner == IntPtr.Zero || GetForegroundWindow() != owner)
                throw new InvalidOperationException("Keep SP in front while Windows prepares the shortcut.");
            pinned = await RequestForId(id);
            return pinned;
        }
        finally
        {
            _pending = false;
            if (!pinned && created != null) File.Delete(created);
        }
    }

    private static async Task<bool> RequestForId(string id)
    {
        // E_FAIL means the process has no explicit ID. An empty string restores that state.
        var hr = GetCurrentProcessExplicitAppUserModelID(out var previous);
        if (hr != unchecked((int)0x80004005)) Marshal.ThrowExceptionForHR(hr);
        Task<bool> result;
        bool allowed;
        Marshal.ThrowExceptionForHR(SetCurrentProcessExplicitAppUserModelID(id));
        try
        {
            var manager = TaskbarManager.GetDefault();
            if (!manager.IsSupported) throw new InvalidOperationException("Windows doesn't support taskbar pin requests here.");
            allowed = manager.IsPinningAllowed;
            // Windows returns true immediately for an existing pin.
            result = manager.RequestPinCurrentAppAsync().AsTask();
            // Windows reads the ID shortly after the request. Restore it before waiting for the user.
            await Task.Delay(150);
        }
        finally { Marshal.ThrowExceptionForHR(SetCurrentProcessExplicitAppUserModelID(previous ?? "")); }
        if (await result) return true;
        if (allowed) return false;
        if (ToastNotificationManager.CreateToastNotifier("Windows.SystemToast.PinConsent").Setting
            is NotificationSetting.DisabledForApplication or NotificationSetting.DisabledForUser)
            throw new InvalidOperationException("Turn on the “Apps” sender in Windows Settings → System → Notifications. If it's already on, toggle it off and back on.");
        throw new InvalidOperationException("Windows isn't allowing pin requests for this shortcut.");
    }

    private static bool Registered(string id)
    {
        var hr = SHParseDisplayName(@"shell:AppsFolder\" + id, IntPtr.Zero, out var item, 0, out _);
        Marshal.FreeCoTaskMem(item);
        return hr == 0 && item != IntPtr.Zero;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr bind, out IntPtr item, uint want, out uint attributes);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("shell32.dll")]
    private static extern int GetCurrentProcessExplicitAppUserModelID([MarshalAs(UnmanagedType.LPWStr)] out string? id);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string id);
}
#endif
