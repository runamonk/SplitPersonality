using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using System;
using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using System.Runtime.InteropServices;

namespace SplitPersonality;

class Program
{
    // Per user, so two people signed in to one computer each get their own copy.
    private static readonly string InstanceName = "SplitPersonality-" + Environment.UserName;

    // Avalonia and SynchronizationContext-dependent APIs are unavailable until AppMain starts.
    [STAThread]
    public static void Main(string[] args)
    {
        // Started from VS Code (its debugger or terminal), this is set, and every program launched from
        // here inherits it. VS Code itself then runs files as Node scripts and quits without a window.
        Environment.SetEnvironmentVariable("ELECTRON_RUN_AS_NODE", null);
#if WINDOWS
        if (args is [TaskbarPin.RequestSwitch, var id, var handle])
        {
            Environment.ExitCode = TaskbarPin.RunPrompt(id, handle);
            return;
        }
#endif
        // Held for the whole run, so a later copy can tell one is already open.
        using var running = new Mutex(false, InstanceName, out var first);
        var settings = AppSettings.Read();
        // From the taskbar menu: a folder for a new tab, or quick open.
        var request = args.Contains(QuickOpen) ? QuickOpen : args.FirstOrDefault(a => a.StartsWith(OpenFolder, StringComparison.Ordinal));
        var reuse = !settings.AllowMultipleCopies && !args.Contains(NewWindow);
        // Not under a debugger: the elevated copy would run without it, and this one would just quit.
        // Nor when the folder opener already asked and was told no.
        var elevate = settings.RunAsAdministrator && !Elevation.IsAdministrator && !System.Diagnostics.Debugger.IsAttached && !args.Contains(NoElevate);
        if (elevate)
        {
            if (!first && reuse && ShowOpenCopy(request)) return;
            if (Elevation.Restart(args)) return;
        }
        // A launcher still returning from UAC mustn't own the elevated window's session.
        using var session = new Mutex(false, InstanceName + "-Session", out var ownsSession);
        if (!elevate && !ownsSession && reuse && ShowOpenCopy(request)) return;
        OwnsSession = ownsSession;
        Ask(request);
        // A Ctrl+N window leaves folders from Explorer and the taskbar to the main one.
        if (OwnsSession || !args.Contains(NewWindow)) ListenForCopies();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Matches SplitPersonalityOpen's NoElevate.
    internal const string NoElevate = "--no-elevate";

    // New window (Ctrl+N): another copy, in single pane, even when only one copy is allowed.
    internal const string NewWindow = "--new-window";

    // Taskbar menu requests: --open=<folder> opens it in a new tab, --quick-open shows quick open.
    internal const string OpenFolder = "--open=", QuickOpen = "--quick-open";
    private static int _quickOpen;
    internal static bool TakeQuickOpen() => Interlocked.Exchange(ref _quickOpen, 0) == 1;

    private static void Ask(string? request)
    {
        if (request == QuickOpen) Interlocked.Exchange(ref _quickOpen, 1);
        else if (request?.StartsWith(OpenFolder, StringComparison.Ordinal) == true && request.Length > OpenFolder.Length) FoldersToOpen.Enqueue(request[OpenFolder.Length..]);
        else if (request is { Length: > 0 } && !request.StartsWith("--", StringComparison.Ordinal)) FoldersToOpen.Enqueue(request);
    }

    // The first copy saves the tabs, layout and window size; later ones would overwrite them with their own.
    internal static bool OwnsSession { get; private set; } = true;

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    // False when the open copy doesn't answer, so this one starts instead of doing nothing.
    private static bool ShowOpenCopy(string? request)
    {
        try
        {
            // Lets the open copy take the foreground; Windows only allows that with this process's say-so.
            if (OperatingSystem.IsWindows()) AllowSetForegroundWindow(-1);
            using var pipe = new NamedPipeClientStream(".", InstanceName, PipeDirection.Out);
            // Connecting alone just brings it forward.
            pipe.Connect(2000);
            if (request is { Length: > 0 }) pipe.Write(Encoding.UTF8.GetBytes(request));
            return true;
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException) { return false; }
    }

    // Folders sent by SplitPersonalityOpen.exe, waiting for the window to open them.
    internal static readonly ConcurrentQueue<string> FoldersToOpen = new();

    // Every copy listens, so turning the setting off works without closing extra copies first.
    // A copy starting up sends nothing; SplitPersonalityOpen.exe sends a folder to open in a new tab.
    private static void ListenForCopies() => new Thread(() =>
    {
        while (true)
        {
            try
            {
                using var pipe = OperatingSystem.IsWindows() && Elevation.IsAdministrator ? ElevatedPipe(InstanceName)
                    : new NamedPipeServerStream(InstanceName, PipeDirection.In,
                        NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);
                try
                {
                    pipe.WaitForConnection();
                    using var reader = new StreamReader(pipe, Encoding.UTF8);
                    Ask(ReadMessage(reader));
                }
                catch (IOException) { continue; }
                catch (TimeoutException) { continue; }
                // Not before Avalonia is up: touching the dispatcher from here would make this thread the UI
                // thread, and startup would then fail. The window opens what's queued once it's open.
                if (Application.Current != null) Dispatcher.UIThread.Post(ShowMainWindow);
            }
            catch (IOException) { return; }
        }
    }) { IsBackground = true }.Start();

    // Run as administrator, the pipe would be out of reach of everything that isn't, the folder opener included.
    // This one is still this user's alone, but open to their ordinary programs; what comes in is only ever
    // used as a folder to show (see MainWindow.OpenSentFolders).
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static NamedPipeServerStream ElevatedPipe(string name)
    {
        var user = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        if (!ConvertStringSecurityDescriptorToSecurityDescriptor($"D:(A;;GA;;;{user})S:(ML;;NW;;;ME)", 1, out var descriptor, IntPtr.Zero))
            throw new IOException("Couldn't make the pipe's security: " + Marshal.GetLastPInvokeError());
        try
        {
            var attributes = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Descriptor = descriptor };
            var handle = CreateNamedPipe($@"\\.\pipe\{name}", PipeAccessInbound, 0, PipeUnlimitedInstances, 0, 4096, 0, ref attributes);
            if (handle.IsInvalid) throw new IOException("Couldn't open the pipe: " + Marshal.GetLastPInvokeError());
            return new NamedPipeServerStream(PipeDirection.In, isAsync: false, isConnected: false, handle);
        }
        finally { LocalFree(descriptor); }
    }

    private const int PipeAccessInbound = 1, PipeUnlimitedInstances = 255;

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr Descriptor;
        public int InheritHandle;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateNamedPipeW")]
    private static extern Microsoft.Win32.SafeHandles.SafePipeHandle CreateNamedPipe(string name, int openMode, int pipeMode,
        int maxInstances, int outBuffer, int inBuffer, int timeout, ref SecurityAttributes attributes);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "ConvertStringSecurityDescriptorToSecurityDescriptorW")]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string sddl, int revision, out IntPtr descriptor, IntPtr size);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    // A sender that never finishes doesn't hold up the next one for long.
    private static string ReadMessage(StreamReader reader)
    {
        return reader.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(2))
            .GetAwaiter().GetResult().Trim();
    }

    private static void ShowMainWindow()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } window }) return;
        if (window.WindowState == WindowState.Minimized)
        {
            // Windows puts a minimized window back the way it was, maximized or not.
            if (OperatingSystem.IsWindows() && window.TryGetPlatformHandle() is { HandleDescriptor: "HWND" } handle)
                ShowWindow(handle.Handle, SwRestore);
            else
                window.WindowState = WindowState.Normal;
        }
        window.Activate();
        if (window is MainWindow main) main.OpenSentFolders();
    }

    private const int SwRestore = 9;

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);
}
