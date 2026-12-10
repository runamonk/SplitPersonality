using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;

namespace SplitPersonality;

internal static class Elevation
{
    public static bool IsAdministrator { get; } =
        OperatingSystem.IsWindows() && new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    // Starts an elevated copy and lets go of the one-copy lock, so the new copy doesn't find this one.
    // False when the user says no to Windows' prompt; this copy then carries on without admin rights.
    public static bool Restart(string[] args, Mutex running)
    {
        if (Environment.ProcessPath is not { } exe) return false;
        var start = new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        try
        {
            Process.Start(start);
            running.Dispose();
            return true;
        }
        catch (Win32Exception) { return false; }
    }
}
