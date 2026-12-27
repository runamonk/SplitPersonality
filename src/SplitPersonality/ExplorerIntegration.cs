using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace SplitPersonality;

// Standing in for File Explorer: folders, drives and Win+E open with SplitPersonalityOpen.exe, which passes
// real folders here and everything else back to Explorer. Only this user's own registry (HKCU) changes, so no
// admin rights; turning it off puts back whatever was the default before.
[SupportedOSPlatform("windows")]
internal sealed class ExplorerIntegration(RegistryKey root, string helper)
{
    private const string Verb = "SplitPersonality";
    // A default verb that was there before, kept beside ours to put back.
    private const string Previous = "SplitPersonalityPrevious";
    // Directory and Drive have their own defaults that win over Folder.
    // CompressedFolder (.zip) and ArchiveFolder (.7z, .tar, .gz… on Windows 11) are Explorer opening archives as folders.
    private static readonly string[] Classes = ["Folder", "Directory", "Drive", "CompressedFolder", "ArchiveFolder"];
    internal static readonly string[] ArchiveClasses = ["CompressedFolder", "ArchiveFolder"];

    // AutoPlay names Folder's own "open" when a drive is plugged in, going around the default above, so it gets
    // a choice of its own. Picked in place of Explorer's "Open folder" only; any other choice is left alone.
    private const string AutoPlay = @"Software\Microsoft\Windows\CurrentVersion\Explorer\AutoplayHandlers";
    private const string Handler = "SplitPersonalityOpenFolder";
    private const string ExplorerHandler = "MSOpenFolder";
    private const string AutoPlayClass = "SplitPersonality.AutoPlay";
    private static readonly string[] AutoPlayEvents = ["StorageOnArrival", "UnknownContentOnArrival", "MixedContentOnArrival"];
    // Matches the helper's: a drive just plugged in goes to Split Personality even with Explorer in front.
    internal const string AutoPlayArgument = "AutoPlay";

    public static ExplorerIntegration ForThisUser() =>
        new(Registry.CurrentUser, Path.Combine(AppContext.BaseDirectory, "SplitPersonalityOpen.exe"));

    public bool HelperExists => File.Exists(helper);

    private string Command => $"\"{helper}\" \"%1\"";
    private const string Startup = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Shortcut = "Split Personality Win+E";
    private const string StopEvent = "SplitPersonality.WinE.Stop";
    private string ShortcutCommand => $"\"{helper}\" --win-e";
    // Archives name their class, so the helper can hand one back to that class's own Open, not to this verb again.
    private string CommandFor(string name) => ArchiveClasses.Contains(name) ? $"{Command} \"{name}\"" : Command;

    public bool IsOn
    {
        get
        {
            using var shell = root.OpenSubKey(ShellKey("Directory"));
            return shell?.GetValue("") as string == Verb;
        }
    }

    // On, but the helper Windows runs is gone, as after moving the app's folder. Another copy's helper
    // that's still there (a debug build, say) is left alone, so the last copy started doesn't take over.
    public bool NeedsRepair
    {
        get
        {
            if (!IsOn) return false;
            // Turned on before archives were taken over too.
            foreach (var name in ArchiveClasses)
            {
                using var shell = root.OpenSubKey(ShellKey(name));
                if (shell?.GetValue("") as string != Verb) return true;
            }
            // Or before drives plugged in were.
            using (var handler = root.OpenSubKey($@"{AutoPlay}\Handlers\{Handler}"))
                if (handler == null) return true;
            using var command = root.OpenSubKey(ShellKey("Directory") + $@"\{Verb}\command");
            if (command?.GetValue("") is not string line) return false;
            if (line == Command)
            {
                using var startup = root.OpenSubKey(Startup);
                return startup?.GetValue(Shortcut) as string != ShortcutCommand;
            }
            var registered = line.StartsWith('"') && line.IndexOf('"', 1) is var end and > 0 ? line[1..end] : line;
            return !File.Exists(registered);
        }
    }

    public void TurnOn()
    {
        if (!HelperExists) throw new FileNotFoundException("SplitPersonalityOpen.exe isn't beside Split Personality.", helper);
        foreach (var name in Classes)
        {
            using var shell = root.CreateSubKey(ShellKey(name));
            var before = shell.GetValue("") as string;
            if (!string.IsNullOrEmpty(before) && before != Verb) shell.SetValue(Previous, before);
            using (var verb = shell.CreateSubKey(Verb))
            {
                verb.SetValue("", "Open in Split Personality");
                verb.SetValue("Icon", Path.Combine(Path.GetDirectoryName(helper)!, "SplitPersonality.exe"));
                using var command = verb.CreateSubKey("command");
                command.SetValue("", CommandFor(name));
            }
            shell.SetValue("", Verb);
        }
        TurnOnAutoPlay();
        using (var startup = root.CreateSubKey(Startup)) startup.SetValue(Shortcut, ShortcutCommand);
        AssociationsChanged();
    }

    public void StartShortcut()
    {
        using var startup = root.OpenSubKey(Startup);
        if (startup?.GetValue(Shortcut) as string != ShortcutCommand || !IsOn) return;
        if (EventWaitHandle.TryOpenExisting(StopEvent, out var running))
        {
            running.Dispose();
            return;
        }
        Process.Start(new ProcessStartInfo(helper) { ArgumentList = { "--win-e" } })?.Dispose();
    }

    public static void StopShortcut()
    {
        if (EventWaitHandle.TryOpenExisting(StopEvent, out var stop))
            using (stop) stop.Set();
    }

    private void TurnOnAutoPlay()
    {
        using (var command = root.CreateSubKey($@"Software\Classes\{AutoPlayClass}\shell\open\command"))
            // The drive last: its "D:\" swallows the quote after it.
            command.SetValue("", $"\"{helper}\" \"{AutoPlayArgument}\" \"%1\"");
        using (var handler = root.CreateSubKey($@"{AutoPlay}\Handlers\{Handler}"))
        {
            handler.SetValue("Action", "Open folder in Split Personality");
            handler.SetValue("Provider", "Split Personality");
            handler.SetValue("DefaultIcon", Path.Combine(Path.GetDirectoryName(helper)!, "SplitPersonality.exe") + ",0");
            handler.SetValue("InvokeProgID", AutoPlayClass);
            handler.SetValue("InvokeVerb", "open");
        }
        foreach (var name in AutoPlayEvents)
        {
            using (var offered = root.CreateSubKey($@"{AutoPlay}\EventHandlers\{name}")) offered.SetValue(Handler, "");
            SwapChoice(name, ExplorerHandler, Handler);
        }
    }

    // The choice AutoPlay settings show and the one it runs, kept the same.
    private void SwapChoice(string name, string from, string to)
    {
        foreach (var place in new[] { "UserChosenExecuteHandlers", "EventHandlersDefaultSelection" })
        {
            using var chosen = root.OpenSubKey($@"{AutoPlay}\{place}\{name}", writable: true);
            if (chosen?.GetValue("") as string == from) chosen.SetValue("", to);
        }
    }

    public void TurnOff()
    {
        using (var startup = root.OpenSubKey(Startup, writable: true))
            startup?.DeleteValue(Shortcut, throwOnMissingValue: false);
        foreach (var name in Classes)
        {
            using (var shell = root.OpenSubKey(ShellKey(name), writable: true))
            {
                if (shell == null) continue;
                if (shell.GetValue("") as string == Verb)
                {
                    if (shell.GetValue(Previous) is string before) shell.SetValue("", before);
                    else shell.DeleteValue("", throwOnMissingValue: false);
                }
                shell.DeleteValue(Previous, throwOnMissingValue: false);
                shell.DeleteSubKeyTree(Verb, throwOnMissingSubKey: false);
                if (shell.ValueCount > 0 || shell.SubKeyCount > 0) continue;
            }
            // Left empty: it was only there for this, so it goes too.
            root.DeleteSubKey(ShellKey(name), throwOnMissingSubKey: false);
        }
        // Explorer's "Open folder" back wherever this was picked.
        foreach (var name in AutoPlayEvents)
        {
            SwapChoice(name, Handler, ExplorerHandler);
            using var offered = root.OpenSubKey($@"{AutoPlay}\EventHandlers\{name}", writable: true);
            offered?.DeleteValue(Handler, throwOnMissingValue: false);
        }
        root.DeleteSubKeyTree($@"{AutoPlay}\Handlers\{Handler}", throwOnMissingSubKey: false);
        root.DeleteSubKeyTree($@"Software\Classes\{AutoPlayClass}", throwOnMissingSubKey: false);
        AssociationsChanged();
    }

    private static string ShellKey(string name) => $@"Software\Classes\{name}\shell";

    // Tells Explorer to read the defaults again, without signing out.
    private static void AssociationsChanged()
    {
        try { SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); } // SHCNE_ASSOCCHANGED, SHCNF_IDLIST
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);
}
