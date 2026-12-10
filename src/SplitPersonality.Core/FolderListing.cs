namespace SplitPersonality.Core;

public static class FolderListing
{
    // Hidden and system items are included; the panel decides whether to show them.
    public static List<FileEntry> List(string folder, CancellationToken token = default)
    {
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
        // Phones, watches and cameras have no drive letter, but belong in the same list.
        if (OperatingSystem.IsWindows())
        {
            try { drives.AddRange(Devices.List()); }
            catch (IOException) { }
        }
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
