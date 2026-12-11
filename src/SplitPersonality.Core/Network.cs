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

    // Linux distros' shares, \\wsl.localhost\Ubuntu, list under Linux rather than as a server.
    public static bool IsLinux(string path) =>
        path.StartsWith(@"\\wsl.localhost\", StringComparison.OrdinalIgnoreCase) || path.StartsWith(@"\\wsl$\", StringComparison.OrdinalIgnoreCase);

    // The WSL distros installed for this user.
    public static List<FileEntry> Distros()
    {
        var distros = new List<FileEntry>();
        if (!OperatingSystem.IsWindows()) return distros;
        try
        {
            using var lxss = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss");
            foreach (var id in lxss?.GetSubKeyNames() ?? [])
            {
                using var key = lxss!.OpenSubKey(id);
                if (key?.GetValue("DistributionName") is string { Length: > 0 } name)
                    distros.Add(new FileEntry(name, $@"\\wsl.localhost\{name}", true, IsDrive: true, Note: "Linux"));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return distros;
    }

    // Discovery is slow (half a minute here), so the list starts with servers already known: connected now,
    // mapped, or opened before. What discovery finds joins them once it is done, and is kept for a while.
    private static readonly object Gate = new();
    private static List<string>? _found;
    private static DateTime _foundAt;
    private static Task? _discovering;
    private static readonly TimeSpan KeepFound = TimeSpan.FromMinutes(5);
    private static Func<List<string>> _discovery = Devices.NetworkServers;

    // Tests stand in for the real thing, which takes half a minute; what was found before is forgotten.
    internal static Func<List<string>> Discovery
    {
        set { lock (Gate) { _discovery = value; _found = null; } }
    }

    public static bool Discovering { get { lock (Gate) return _discovering != null; } }

    public static List<FileEntry> Computers(IEnumerable<string> recent)
    {
        var servers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Add(string path, string note)
        {
            if (ServerOf(path) is { } name) servers.TryAdd(name, note);
        }
        foreach (var path in Connections()) Add(path, "Connected");
        foreach (var path in recent) Add(path, "Opened before");
        lock (Gate) foreach (var path in _found ?? []) Add(path, "On the network");
        return servers.Select(s => new FileEntry(s.Key, @"\\" + s.Key, true, null, null, FileAttributes.Directory, Note: s.Value)).ToList();
    }

    // Runs discovery unless a recent one is still fresh. Done when it is.
    public static Task Discover()
    {
        lock (Gate)
        {
            if (_discovering != null) return _discovering;
            if (_found != null && DateTime.UtcNow - _foundAt < KeepFound) return Task.CompletedTask;
            return _discovering = Task.Run(() =>
            {
                List<string> found;
                try { found = _discovery(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { found = []; }
                lock (Gate) { _found = found; _foundAt = DateTime.UtcNow; _discovering = null; }
            });
        }
    }

    // "ANTON" from \\anton\share\folder; null for Linux and for paths that aren't on the network.
    internal static string? ServerOf(string path)
    {
        if (!path.StartsWith(@"\\", StringComparison.Ordinal) || path.Length < 3 || path[2] is '?' or '.') return null;
        var name = path[2..].Split('\\')[0];
        return name.Length == 0 || name.Equals("wsl.localhost", StringComparison.OrdinalIgnoreCase) || name.Equals("wsl$", StringComparison.OrdinalIgnoreCase) ? null : name;
    }

    // Shares connected now or remembered from an earlier session, mapped drives among them.
    private static List<string> Connections()
    {
        var found = new List<string>();
        if (!OperatingSystem.IsWindows()) return found;
        foreach (var scope in new[] { 1, 3 }) // connected, remembered
        {
            if (WNetOpenEnumW(scope, 0, 0, 0, out var handle) != 0) continue;
            var buffer = Marshal.AllocHGlobal(16384);
            try
            {
                while (true)
                {
                    int count = -1, size = 16384;
                    if (WNetEnumResourceW(handle, ref count, buffer, ref size) != 0) break;
                    var step = Marshal.SizeOf<NetResource>();
                    for (var i = 0; i < count; i++)
                        if (Marshal.PtrToStructure<NetResource>(buffer + i * step).RemoteName is { } remote) found.Add(remote);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
                WNetCloseEnum(handle);
            }
        }
        return found;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetOpenEnumW(int scope, int type, int usage, nint resource, out nint handle);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetEnumResourceW(nint handle, ref int count, nint buffer, ref int size);

    [DllImport("mpr.dll")]
    private static extern int WNetCloseEnum(nint handle);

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
