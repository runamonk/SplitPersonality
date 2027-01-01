using System.Diagnostics;
using System.Runtime.InteropServices;
using SplitPersonality.Core;

// Installs a downloaded update once Split Personality has closed, then starts it again.
// Split Personality runs this from a temp copy, so nothing in the app folder is in use.
const uint OkCancel = 1, Warning = 0x30, Information = 0x40;
const int ClickedOk = 1;

var options = new Dictionary<string, string>();
for (var i = 0; i + 1 < args.Length; i += 2) options[args[i]] = args[i + 1];
if (!options.TryGetValue("--pid", out var pid) || !options.TryGetValue("--zip", out var zip) ||
    !options.TryGetValue("--app", out var app) || !options.TryGetValue("--from", out var from))
{
    MessageBoxW(0, "Use Check for updates in Split Personality to update it.", "Split Personality", Information);
    return 1;
}
var exe = Path.GetFullPath(Path.Combine(app, "SplitPersonality.exe"));
var helper = Path.GetFullPath(Path.Combine(app, "SplitPersonalityOpen.exe"));

try
{
    try
    {
        using var closing = Process.GetProcessById(int.Parse(pid));
        closing.WaitForExit(TimeSpan.FromMinutes(1));
    }
    catch (ArgumentException) { } // Already closed.
    while (IsRunning(exe) || IsRunning(helper, waitMilliseconds: 2000))
        if (MessageBoxW(0, "Close Split Personality and its folder opener to finish updating, then click OK.", "Split Personality update", OkCancel | Information) != ClickedOk)
            return 0;
    UpdateInstaller.Install(zip, app, from);
}
catch (Exception e)
{
    MessageBoxW(0, "Split Personality could not be updated.\n\n" + e.Message, "Split Personality update", Warning);
}

try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = app }); }
catch (Exception e) { MessageBoxW(0, "Split Personality could not be started.\n\n" + e.Message, "Split Personality update", Warning); }
return 0;

static bool IsRunning(string exe, int waitMilliseconds = 0)
{
    foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
        using (process)
        {
            try
            {
                if (string.Equals(process.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase)
                    && !process.WaitForExit(waitMilliseconds)) return true;
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } // Exited or not ours.
        }
    return false;
}

[DllImport("user32.dll", CharSet = CharSet.Unicode)]
static extern int MessageBoxW(nint owner, string text, string caption, uint type);
