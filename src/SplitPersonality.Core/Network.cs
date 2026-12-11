using System.Runtime.InteropServices;

namespace SplitPersonality.Core;

// Network places that turn us away for want of a login get Windows' own sign-in box, as in Explorer.
public static class Network
{
    // Access denied, not signed in, wrong name or password.
    private static readonly int[] LoginErrors = [5, 86, 1244, 1326];

    public static bool WantsLogin(string path, Exception error) =>
        path.StartsWith(@"\\", StringComparison.Ordinal) && LoginErrors.Contains(error.HResult & 0xFFFF)
        && (error.HResult >>> 16 == 0x8007 || error is UnauthorizedAccessException);

    // Shows the sign-in box for the share, or for the server when no share is given. False when cancelled or refused.
    public static bool SignIn(string path, nint owner)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var parts = path.TrimStart('\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return false;
        var remote = parts.Length == 1 ? $@"\\{parts[0]}\IPC$" : $@"\\{parts[0]}\{parts[1]}";
        var resource = new NetResource { Type = parts.Length == 1 ? 0 : 1, RemoteName = remote };
        return WNetAddConnection3W(owner, ref resource, null, null, ConnectInteractive | ConnectPrompt) == 0;
    }

    private const uint ConnectInteractive = 0x8, ConnectPrompt = 0x10;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NetResource
    {
        public int Scope, Type, DisplayType, Usage;
        public string? LocalName, RemoteName, Comment, Provider;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetAddConnection3W(nint owner, ref NetResource resource, string? password, string? user, uint flags);
}
