#if WINDOWS
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Threading;
using SplitPersonality.Core;
using Windows.UI.Notifications;
using Windows.UI.Shell;

namespace SplitPersonality;

internal static class TaskbarPin
{
    private static bool _pending;
    internal const string RequestSwitch = "--request-taskbar-pin";
    private enum Result { Failed = 100, Pinned, Cancelled, LostFocus, NotAllowed, Unsupported, NotificationsOff, Unverified, NoFocus, NotRegistered }

    internal static async Task<bool> Request(string path, IntPtr owner, Action<string> showStatus)
    {
        if (_pending) throw new InvalidOperationException("A taskbar pin request is already open.");
        _pending = true;
        string? created = null;
        var keep = false;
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
            var app = Path.Combine(AppContext.BaseDirectory, "SplitPersonality.exe");
            while (true)
            {
                if (GetForegroundWindow() != owner)
                {
                    showStatus("Return to Split Personality to continue pinning.");
                    while (IsWindow(owner) && GetForegroundWindow() != owner)
                        await Task.Delay(200);
                }
                if (!IsWindow(owner)) return false;
                showStatus("Waiting for Windows to confirm the taskbar pin…");
                using var prompt = Process.Start(new ProcessStartInfo(app)
                {
                    UseShellExecute = false, ArgumentList = { RequestSwitch, id, owner.ToString() }
                }) ?? throw new IOException("The taskbar prompt couldn't start.");
                AllowSetForegroundWindow(prompt.Id);
                await prompt.WaitForExitAsync();
                switch ((Result)prompt.ExitCode)
                {
                    case Result.Pinned:
                        keep = true;
                        return true;
                    case Result.Cancelled: return false;
                    case Result.LostFocus: continue;
                    case Result.NoFocus:
                        throw new InvalidOperationException("Windows couldn't give the pin request focus.");
                    case Result.NotRegistered:
                        throw new InvalidOperationException("Windows couldn't find the launcher in Start.");
                    case Result.Failed:
                        throw new InvalidOperationException("Couldn't start the Windows pin request.");
                    case Result.NotificationsOff:
                        throw new InvalidOperationException("Turn on the “Apps” sender in Windows Settings → System → Notifications. If it's already on, toggle it off and back on.");
                    case Result.Unsupported:
                        throw new InvalidOperationException("Windows doesn't support taskbar pin requests here.");
                    case Result.NotAllowed:
                        throw new InvalidOperationException("Windows isn't allowing pin requests for this shortcut.");
                    case Result.Unverified:
                        keep = true;
                        throw new InvalidOperationException("Windows accepted the request but couldn't confirm the pin. Check the taskbar.");
                    default:
                        // A request may still be in progress if the helper failed.
                        keep = true;
                        throw new InvalidOperationException($"Couldn't verify the taskbar pin (0x{prompt.ExitCode:X8}).");
                }
            }
        }
        finally
        {
            _pending = false;
            if (!keep && created != null)
            {
                try { File.Delete(created); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Debug.WriteLine(e); }
            }
        }
    }

    internal static int RunPrompt(string id, string handle)
    {
        const string prefix = "SplitPersonality.Pin.";
        if (!id.StartsWith(prefix, StringComparison.Ordinal) || id.Length != prefix.Length + 64 ||
            !id.Skip(prefix.Length).All(char.IsAsciiHexDigit) ||
            !IntPtr.TryParse(handle, out var owner) || !IsWindow(owner) ||
            SetCurrentProcessExplicitAppUserModelID(id) != 0) return (int)Result.Failed;
        if (!Registered(id)) return (int)Result.NotRegistered;

        Program.BuildAvaloniaApp().SetupWithoutStarting();
        using var done = new CancellationTokenSource();
        var result = (int)Result.Failed;
        Dispatcher.UIThread.Post(async () =>
        {
            try { result = (int)await RequestForId(owner); }
            catch (OperationCanceledException) { result = (int)Result.Cancelled; }
            catch (Exception e) { result = e.HResult; }
            finally { done.Cancel(); }
        });
        Dispatcher.UIThread.MainLoop(done.Token);
        return result;
    }

    private static async Task<Result> RequestForId(IntPtr owner)
    {
        var manager = TaskbarManager.GetDefault();
        if (!manager.IsSupported) return Result.Unsupported;
        if (await manager.IsCurrentAppPinnedAsync()) return Result.Pinned;

        // Windows requires a foreground UI thread. A zero-size tool window has no taskbar button.
        const uint WS_EX_TOOLWINDOW = 0x80, WS_POPUP = 0x80000000;
        var window = CreateWindowEx(WS_EX_TOOLWINDOW, "STATIC", "", WS_POPUP, 0, 0, 0, 0, 0, 0, 0, 0);
        if (window == 0) return Result.Failed;
        try
        {
            if (GetForegroundWindow() != owner) return Result.LostFocus;
            ShowWindow(window, 4); // SW_SHOWNOACTIVATE
            if (!SetForegroundWindow(window) || GetForegroundWindow() != window)
                return GetForegroundWindow() == owner ? Result.NoFocus : Result.LostFocus;
            var allowed = manager.IsPinningAllowed;
            // Keep the helper active until Windows takes over the confirmation.
            if (await manager.RequestPinCurrentAppAsync())
                return await manager.IsCurrentAppPinnedAsync() ? Result.Pinned : Result.Unverified;
            if (allowed) return Result.Cancelled;
            return ToastNotificationManager.CreateToastNotifier("Windows.SystemToast.PinConsent").Setting
                is NotificationSetting.DisabledForApplication or NotificationSetting.DisabledForUser
                ? Result.NotificationsOff : Result.NotAllowed;
        }
        finally
        {
            if (GetForegroundWindow() == window) SetForegroundWindow(owner);
            DestroyWindow(window);
        }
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

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr window);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string id);
}
#endif
