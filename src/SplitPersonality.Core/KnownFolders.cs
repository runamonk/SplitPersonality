using System.Runtime.InteropServices;

namespace SplitPersonality.Core;

// Explorer's names for the user's folders: shell:Downloads, shell:Documents\Notes. Windows says where they are,
// so they follow OneDrive and other redirection, and a favorite stored this way works on any PC.
public static class KnownFolders
{
    private static readonly Dictionary<string, Guid> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Desktop"] = new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641"),
        ["Documents"] = new("FDD39AD0-238F-46AF-ADB4-6C85480369C7"),
        ["Personal"] = new("FDD39AD0-238F-46AF-ADB4-6C85480369C7"),
        ["Downloads"] = new("374DE290-123F-4565-9164-39C4925E467B"),
        ["Music"] = new("4BD8D571-6D19-48D3-BE97-422220080E43"),
        ["My Music"] = new("4BD8D571-6D19-48D3-BE97-422220080E43"),
        ["Pictures"] = new("33E28130-4E1E-4676-835A-98395C3BC3BB"),
        ["My Pictures"] = new("33E28130-4E1E-4676-835A-98395C3BC3BB"),
        ["Videos"] = new("18989B1D-99B5-455B-841C-AB7C74E4DDFC"),
        ["My Video"] = new("18989B1D-99B5-455B-841C-AB7C74E4DDFC"),
        ["Profile"] = new("5E6C858F-0E22-4760-9AFE-EA3317B67173"),
        ["OneDrive"] = new("A52BBA46-E9E1-435F-B3D9-28DAA648C0F6"),
        ["AppData"] = new("3EB685DB-65F9-4CF6-A03A-E3EF65729F3D"),
        ["Local AppData"] = new("F1B32785-6FBA-4FCF-9D55-7B8E7F157091"),
        ["Startup"] = new("B97D20BB-F46A-4C97-BA10-5E3608430854"),
        ["SendTo"] = new("8983036C-27C0-404B-8F08-102D10DCFD74"),
        ["Templates"] = new("A63293E8-664E-48DB-A079-DF759E0509F7"),
    };

    private const string Prefix = "shell:";

    // The ones offered when adding a favorite, in this order. The rest are other names for the same folders.
    public static readonly string[] Offered =
        ["Desktop", "Documents", "Downloads", "Pictures", "Music", "Videos", "Profile", "OneDrive", "AppData", "Local AppData",
         "Startup", "SendTo", "Templates"];

    // True for shell:Downloads and shell:Downloads\more, but not a device's shell: path.
    public static bool IsKnown(string path) => Split(path) is not null;

    // The real folder for shell:Name\rest; anything else comes back as it was.
    public static string Resolve(string path)
    {
        if (Split(path) is not var (id, rest) || Locate(id) is not { } folder) return path;
        return rest.Length == 0 ? folder : Path.Combine(folder, rest);
    }

    private static (Guid Id, string Tail)? Split(string path)
    {
        if (!path.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var text = path[Prefix.Length..];
        var slash = text.IndexOfAny(['\\', '/']);
        var name = slash < 0 ? text : text[..slash];
        return Names.TryGetValue(name, out var id) ? (id, slash < 0 ? "" : text[(slash + 1)..].TrimStart('\\', '/')) : null;
    }

    private static string? Locate(Guid id)
    {
        if (!OperatingSystem.IsWindows()) return null;
        if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var path) != 0) return null;
        try { return Marshal.PtrToStringUni(path); }
        finally { Marshal.FreeCoTaskMem(path); }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
}
