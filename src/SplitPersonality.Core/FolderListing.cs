using System.Runtime.InteropServices;

namespace SplitPersonality.Core;

public static class FolderListing
{
    // Hidden and system items are included; the panel decides whether to show them.
    public static List<FileEntry> List(string folder, CancellationToken token = default)
    {
        if (PathRules.IsServer(folder)) return Shares(folder);
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false };
        var entries = new List<FileEntry>();
        foreach (var info in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", options))
        {
            token.ThrowIfCancellationRequested();
            var isFolder = (info.Attributes & FileAttributes.Directory) != 0;
            DateTime? modified = null;
            try { modified = info.LastWriteTime; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            entries.Add(new FileEntry(info.Name, info.FullName, isFolder, isFolder ? null : ((FileInfo)info).Length, modified, info.Attributes));
        }
        return entries;
    }

    // A server's shared folders, as Explorer shows them: printers and hidden ones (C$, ADMIN$) left out.
    public static List<FileEntry> Shares(string server)
    {
        if (!OperatingSystem.IsWindows()) return [];
        var code = NetShareEnum(server, 1, out var buffer, -1, out var read, out _, 0);
        try
        {
            if (code != 0) throw new IOException(new System.ComponentModel.Win32Exception(code).Message, unchecked((int)0x80070000) | code);
            var shares = new List<FileEntry>();
            var size = Marshal.SizeOf<ShareInfo1>();
            for (var i = 0; i < read; i++)
            {
                var share = Marshal.PtrToStructure<ShareInfo1>(buffer + i * size);
                if (share.Type != 0 || share.Name.EndsWith('$')) continue; // 0 is a disk share
                shares.Add(new FileEntry(share.Name, Path.Combine(server, share.Name), true, null, null, FileAttributes.Directory,
                    Note: string.IsNullOrWhiteSpace(share.Remark) ? null : share.Remark));
            }
            return shares;
        }
        finally { if (buffer != 0) NetApiBufferFree(buffer); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShareInfo1 { public string Name; public uint Type; public string Remark; }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetShareEnum(string server, int level, out nint buffer, int maxLength, out int read, out int total, int resume);

    [DllImport("netapi32.dll")]
    private static extern int NetApiBufferFree(nint buffer);

    // "Windows (C:)" with its free space. A drive that isn't ready (an empty card reader) is listed without details.
    public static List<FileEntry> Drives()
    {
        var drives = new List<FileEntry>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            var letter = drive.Name.TrimEnd('\\');
            string? label = null, note = null;
            long? size = null;
            try
            {
                if (drive.IsReady)
                {
                    label = drive.VolumeLabel;
                    size = drive.TotalSize;
                    note = $"{SizeText.Short(drive.AvailableFreeSpace)} free of {SizeText.Short(drive.TotalSize)}";
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            var kind = drive.DriveType switch
            {
                DriveType.Network => "Network drive",
                DriveType.Removable => "Removable drive",
                DriveType.CDRom => "Disc drive",
                _ => "Local disk"
            };
            var name = string.IsNullOrWhiteSpace(label) ? $"{kind} ({letter})" : $"{label} ({letter})";
            drives.Add(new FileEntry(name, drive.Name, true, size, IsDrive: true, Note: note ?? kind));
        }
        // Drives mapped in the normal session don't show up while running as administrator; they open by their share instead.
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var mapped = Microsoft.Win32.Registry.CurrentUser.OpenSubKey("Network");
                foreach (var letter in mapped?.GetSubKeyNames() ?? [])
                {
                    if (letter.Length != 1 || drives.Any(d => d.Path.StartsWith(letter + ":", StringComparison.OrdinalIgnoreCase))) continue;
                    using var key = mapped!.OpenSubKey(letter);
                    if (key?.GetValue("RemotePath") is not string remote || !remote.StartsWith(@"\\", StringComparison.Ordinal)) continue;
                    var share = remote.TrimEnd('\\');
                    var cut = share.LastIndexOf('\\');
                    drives.Add(new FileEntry($"{share[(cut + 1)..]} on {share[2..cut]} ({letter.ToUpperInvariant()}:)", share, true,
                        IsDrive: true, Note: "Network drive"));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        // Phones, watches and cameras have no drive letter, but belong in the same list.
        if (OperatingSystem.IsWindows())
        {
            try { drives.AddRange(Devices.List()); }
            catch (IOException) { }
        }
        // The network, and Linux when there is a distro to show.
        drives.Add(new FileEntry("Network", Location.Network.Path, true, IsDrive: true, Note: "Computers on the network"));
        if (Network.Distros().Count > 0) drives.Add(new FileEntry("Linux", Location.Linux.Path, true, IsDrive: true, Note: "WSL"));
        return drives;
    }

    // Windows won't take these in a name, and a name can't be . or .. or end in a space or dot.
    public static string ValidateName(string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0) throw new IOException("Type a name.");
        if (trimmed is "." or "..") throw new IOException("That name is taken by Windows.");
        if (trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || trimmed.IndexOfAny(['<', '>', ':', '"', '/', '\\', '|', '?', '*']) >= 0)
            throw new IOException("A name can't contain any of these: \\ / : * ? \" < > |");
        if (trimmed.EndsWith('.')) throw new IOException("A name can't end with a dot.");
        return trimmed;
    }
}
