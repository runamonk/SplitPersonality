using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;

namespace SplitPersonality;

internal static class Elevation
{
    public static bool IsAdministrator { get; } =
        OperatingSystem.IsWindows() && new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    // The caller exits only when the elevated copy started.
    // False when the user says no to Windows' prompt; this copy then carries on without admin rights.
    public static bool Restart(string[] args)
    {
        if (Environment.ProcessPath is not { } exe) return false;
        var start = new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        try
        {
            using var process = Process.Start(start);
            return process != null;
        }
        catch (Win32Exception) { return false; }
    }
}
