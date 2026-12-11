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
    // Folder covers Win+E and every other folder; Directory and Drive have their own defaults that win over it.
    // CompressedFolder (.zip) and ArchiveFolder (.7z, .tar, .gz… on Windows 11) are Explorer opening archives as folders.
    private static readonly string[] Classes = ["Folder", "Directory", "Drive", "CompressedFolder", "ArchiveFolder"];
    internal static readonly string[] ArchiveClasses = ["CompressedFolder", "ArchiveFolder"];

    public static ExplorerIntegration ForThisUser() =>
        new(Registry.CurrentUser, Path.Combine(AppContext.BaseDirectory, "SplitPersonalityOpen.exe"));

    public bool HelperExists => File.Exists(helper);

    private string Command => $"\"{helper}\" \"%1\"";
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
            using var command = root.OpenSubKey(ShellKey("Directory") + $@"\{Verb}\command");
            if (command?.GetValue("") is not string line || line == Command) return false;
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
        AssociationsChanged();
    }

    public void TurnOff()
    {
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
