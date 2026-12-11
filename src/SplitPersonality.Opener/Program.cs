using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

// Windows runs this to open a folder while Split Personality stands in for File Explorer.
// Folders and drives go to Split Personality: to the open copy over its pipe, or to one it starts.
// Anything else (Control Panel, the Recycle Bin, a folder that's gone) and every failure goes to
// File Explorer, so folders still open with Split Personality broken or deleted.
static class Program
{
    // This PC, Home and Quick access. Win+E opens one of these; Split Personality shows its drives list.
    private static readonly string[] ComputerFolders =
    [
        "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}", "::{F874310E-B6B7-47DC-BC84-B9E6B38F5903}", "::{679F85CB-0220-4080-B29B-5540CC05AAB6}"
    ];

    static void Main(string[] args)
    {
        var original = args.Length > 0 ? Repair(args[0]) : "";
        var target = Target(original);
        Log($"Asked to open [{string.Join("] [", args)}]: " + (target == null ? "not a folder, so Explorer" : $"sending {target}"));
        if (target == null || !Send(target)) OpenInExplorer(original);
    }

    // What happened, for when a folder doesn't open where it should. Never in the way of opening it.
    private static void Log(string text)
    {
        try
        {
            var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SplitPersonality", "opener.log");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            if (File.Exists(file) && new FileInfo(file).Length > 100_000) File.Delete(file);
            File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{Environment.ProcessId}] {text}{Environment.NewLine}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // Windows runs "...exe" "%1", so a drive's "C:\" arrives as "C:\"" and the backslash escapes the
    // closing quote: the argument is C:" instead of C:\. Any path ending in a backslash does the same.
    internal static string Repair(string argument) => argument.EndsWith('"') ? argument[..^1].TrimEnd('\\') + "\\" : argument;

    // What to tell Split Personality: a folder's path, "Computer", or null for Explorer to deal with.
    internal static string? Target(string argument)
    {
        var text = argument.Trim().Trim('"');
        if (text.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) text = text[6..];
        if (text.Length == 0 || ComputerFolders.Any(c => text.Equals(c, StringComparison.OrdinalIgnoreCase))) return "Computer";
        if (text.StartsWith("::")) return null;
        try { return Path.IsPathFullyQualified(text) && Directory.Exists(text) ? text : null; }
        catch (Exception e) when (e is ArgumentException or IOException) { return null; }
    }

    // False when Split Personality isn't beside this, can't start, or doesn't answer.
    private static bool Send(string target)
    {
        var app = Path.Combine(AppContext.BaseDirectory, "SplitPersonality.exe");
        if (!File.Exists(app)) { Log($"{app} isn't there, so Explorer"); return false; }
        // Lets Split Personality take the foreground; Windows gave that right to this process, not to it.
        AllowSetForegroundWindow(-1);
        var name = "SplitPersonality-" + Environment.UserName;
        try
        {
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.Out);
            if (IsRunning(name)) pipe.Connect(10000);
            else
            {
                // Not running: start it, then wait for it to listen. The folder opens once its start folders have.
                Log($"Not running; starting {app}");
                Start(app);
                pipe.Connect(20000);
            }
            var bytes = Encoding.UTF8.GetBytes(target);
            pipe.Write(bytes);
            pipe.Flush();
            Log("Sent");
            return true;
        }
        // An elevated copy that won't let this in, one that never answered: Explorer it is.
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Log($"Couldn't send ({e.GetType().Name}: {e.Message}), so Explorer");
            return false;
        }
    }

    // Split Personality holds a lock named like its pipe for as long as it runs. Asking for the lock is
    // instant, where trying the pipe has to wait to find out nobody is there.
    internal static bool IsRunning(string name)
    {
        try
        {
            if (!Mutex.TryOpenExisting(name, out var running)) return false;
            running.Dispose();
            return true;
        }
        // Held by a copy run as administrator: there, just out of reach.
        catch (UnauthorizedAccessException) { return true; }
    }

    // Run as administrator, it would only start again elevated; starting it elevated here saves that second start.
    // If the prompt is turned down, it runs without, and is told not to ask again.
    private static void Start(string app)
    {
        if (WantsAdministrator())
        {
            try
            {
                Process.Start(new ProcessStartInfo(app) { UseShellExecute = true, Verb = "runas", WorkingDirectory = AppContext.BaseDirectory })?.Dispose();
                return;
            }
            catch (System.ComponentModel.Win32Exception) { Log("Not run as administrator"); }
            Process.Start(new ProcessStartInfo(app, NoElevate) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory })?.Dispose();
            return;
        }
        Process.Start(new ProcessStartInfo(app) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory })?.Dispose();
    }

    // Tells Split Personality not to ask for administrator rights this time. Matches its Program.NoElevate.
    internal const string NoElevate = "--no-elevate";

    // The setting, read straight from the file: this exe is too small to take in Split Personality's settings code.
    internal static bool WantsAdministrator(string? file = null)
    {
        try
        {
            file ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SplitPersonality", "settings.json");
            return File.Exists(file) && System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(file), "\"RunAsAdministrator\"\\s*:\\s*true");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    // Explorer's own command line opens the folder itself, without asking Windows again (which would come back here).
    private static void OpenInExplorer(string argument)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
        if (argument.Length > 0) start.ArgumentList.Add(argument);
        try { Process.Start(start)?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { }
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
