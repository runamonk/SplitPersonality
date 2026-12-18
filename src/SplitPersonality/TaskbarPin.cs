#if WINDOWS
using System.Runtime.InteropServices;
using SplitPersonality.Core;
using Windows.UI.Shell;

namespace SplitPersonality;

internal static class TaskbarPin
{
    private static bool _pending;

    // Called on the foreground UI thread. The app ID belongs to the whole process.
    internal static async Task<bool> Request(string path)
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
        Marshal.ThrowExceptionForHR(SetCurrentProcessExplicitAppUserModelID(id));
        try
        {
            var manager = TaskbarManager.GetDefault();
            // IsPinningAllowed can be stale for a newly registered desktop shortcut.
            if (!manager.IsSupported) throw new InvalidOperationException("Windows doesn't support taskbar pin requests here.");
            result = manager.RequestPinCurrentAppAsync().AsTask();
            // Windows reads the ID shortly after the request. Restore it before waiting for the user.
            await Task.Delay(150);
        }
        finally { Marshal.ThrowExceptionForHR(SetCurrentProcessExplicitAppUserModelID(previous ?? "")); }
        return await result;
    }

    private static bool Registered(string id)
    {
        var hr = SHParseDisplayName(@"shell:AppsFolder\" + id, IntPtr.Zero, out var item, 0, out _);
        Marshal.FreeCoTaskMem(item);
        return hr == 0 && item != IntPtr.Zero;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr bind, out IntPtr item, uint want, out uint attributes);

    [DllImport("shell32.dll")]
    private static extern int GetCurrentProcessExplicitAppUserModelID([MarshalAs(UnmanagedType.LPWStr)] out string? id);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string id);
}
#endif
