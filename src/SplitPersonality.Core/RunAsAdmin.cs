using Microsoft.Win32;

namespace SplitPersonality.Core;

// A program's "Run this program as an administrator", as Explorer's Compatibility tab sets it for this user:
// a word in the program's entry under AppCompatFlags\Layers, beside any other compatibility settings.
public static class RunAsAdmin
{
    private const string Layers = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers";
    private const string Word = "RUNASADMIN";

    public static bool Get(string program)
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var key = Registry.CurrentUser.OpenSubKey(Layers);
        return key?.GetValue(program) is string value && value.Split(' ').Contains(Word, StringComparer.OrdinalIgnoreCase);
    }

    // Keeps the program's other compatibility settings as they are.
    public static void Set(string program, bool on)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var key = Registry.CurrentUser.CreateSubKey(Layers);
        var words = (key.GetValue(program) as string ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w != "~" && !w.Equals(Word, StringComparison.OrdinalIgnoreCase)).ToList();
        if (on) words.Add(Word);
        if (words.Count == 0) key.DeleteValue(program, throwOnMissingValue: false);
        else key.SetValue(program, "~ " + string.Join(' ', words));
    }
}
