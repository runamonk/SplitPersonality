#if WINDOWS
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using SplitPersonality.Core;
using Windows.UI.Notifications;
using Windows.UI.Shell;

namespace SplitPersonality;

internal static class TaskbarPin
{
    private static bool _pending;

    internal const string RequestSwitch = "--request-taskbar-pin";
    private enum Result { Cancelled, Pinned, NoFocus, NotAllowed, Unsupported, Failed, NotificationsOff }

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

    // A process's taskbar identity must be in place before it creates a window.
    private static async Task<bool> RequestForId(string id)
    {
        var app = Path.Combine(AppContext.BaseDirectory, "SplitPersonality.exe");
        using var prompt = Process.Start(new ProcessStartInfo(app)
        {
            UseShellExecute = false, ArgumentList = { RequestSwitch, id }
        }) ?? throw new IOException("The taskbar prompt couldn't start.");
        await prompt.WaitForExitAsync();
        return (Result)prompt.ExitCode switch
        {
            Result.Pinned => true,
            Result.Cancelled => false,
            Result.NoFocus => throw new InvalidOperationException("The pin window didn't get focus."),
            Result.NotAllowed => throw new InvalidOperationException("Windows isn't allowing pin requests for this shortcut."),
            Result.Unsupported => throw new InvalidOperationException("Windows doesn't support taskbar pin requests here."),
            Result.NotificationsOff => throw new InvalidOperationException("Turn on the “Apps” sender in Windows Settings → System → Notifications. If it's already on, toggle it off and back on."),
            _ => throw new InvalidOperationException($"The Windows taskbar prompt failed (0x{prompt.ExitCode:X8}).")
        };
    }

    internal static int RunPrompt(string id)
    {
        const string prefix = "SplitPersonality.Pin.";
        if (!id.StartsWith(prefix, StringComparison.Ordinal) || id.Length != prefix.Length + 64 ||
            !id.Skip(prefix.Length).All(char.IsAsciiHexDigit) || !Registered(id) ||
            SetCurrentProcessExplicitAppUserModelID(id) != 0) return (int)Result.Failed;
        return Program.BuildAvaloniaApp().StartWithClassicDesktopLifetime([RequestSwitch, id]);
    }

    internal static Window PromptWindow(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var button = new Button
        {
            Content = "Checking taskbar…", IsEnabled = false, Margin = new Thickness(24),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var window = new Window
        {
            Title = "Pin to taskbar", WindowStartupLocation = WindowStartupLocation.CenterScreen,
            SizeToContent = SizeToContent.Height, Width = 360, CanResize = false,
            Content = button
        };
        window.Opened += async (_, _) =>
        {
            try
            {
                var manager = TaskbarManager.GetDefault();
                if (!manager.IsSupported) { desktop.Shutdown((int)Result.Unsupported); return; }
                if (await manager.IsCurrentAppPinnedAsync()) { desktop.Shutdown((int)Result.Pinned); return; }
                button.Content = "Request pin from Windows";
                button.IsEnabled = true;
            }
            catch (Exception e) { desktop.Shutdown(e.HResult); }
        };
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try
            {
                if (GetForegroundWindow() != window.TryGetPlatformHandle()?.Handle)
                {
                    desktop.Shutdown((int)Result.NoFocus);
                    return;
                }
                var manager = TaskbarManager.GetDefault();
                var allowed = manager.IsPinningAllowed;
                button.Content = "Confirm the pin in Windows.";
                var pinned = await manager.RequestPinCurrentAppAsync();
                var result = pinned ? Result.Pinned : allowed ? Result.Cancelled : Result.NotAllowed;
                if (result == Result.NotAllowed && ToastNotificationManager.CreateToastNotifier("Windows.SystemToast.PinConsent").Setting
                    is NotificationSetting.DisabledForApplication or NotificationSetting.DisabledForUser)
                    result = Result.NotificationsOff;
                desktop.Shutdown((int)result);
            }
            catch (Exception e) { desktop.Shutdown(e.HResult); }
        };
        return window;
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

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string id);
}
#endif
