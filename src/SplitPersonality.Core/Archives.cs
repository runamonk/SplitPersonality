using System.Formats.Tar;
using CompressionLevel = System.IO.Compression.CompressionLevel;
using GZipStream = System.IO.Compression.GZipStream;
using System.Text;
using ICSharpCode.SharpZipLib.Zip;
using SharpCompress.Archives;
using SharpCompress.Readers;

namespace SplitPersonality.Core;

public enum ArchiveFormat { Zip, Tar, TarGz }

// AES-256 is the safe one. ZipCrypto is weak, but Windows Explorer can open it.
public enum ZipEncryption { Aes256, ZipCrypto }

// Level runs from 0 (just store) to 9 (smallest). Passwords work for zips only.
public sealed record ArchiveOptions(ArchiveFormat Format = ArchiveFormat.Zip, string? Password = null,
    ZipEncryption Encryption = ZipEncryption.Aes256, int Level = 6);

// Key is the entry's name with / between folders and no trailing /; Raw is the name exactly as stored, to find it again.
// An archive can store one name more than once: Occurrence tells those apart, 0 for the first.
public sealed record ArchiveItem(string Key, string Raw, bool IsFolder, long Size, DateTime? Modified, bool IsEncrypted, int Occurrence = 0);

// WrongPassword is false when no password was given yet.
public sealed class ArchivePasswordException(bool wrongPassword, string message) : IOException(message)
{
    public bool WrongPassword { get; } = wrongPassword;
}

public static class ArchiveFormats
{
    private static readonly string[] Extensions = [".zip", ".7z", ".rar", ".tar", ".tgz", ".gz", ".tbz", ".tbz2", ".bz2", ".txz", ".xz", ".iso"];

    public static bool IsDiscImage(string path) => path.EndsWith(".iso", StringComparison.OrdinalIgnoreCase);

    public static bool IsArchive(string path) => Extensions.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    public static string Extension(ArchiveFormat format) => format switch
    {
        ArchiveFormat.Tar => ".tar",
        ArchiveFormat.TarGz => ".tar.gz",
        _ => ".zip"
    };

    // By what's inside, not the name: a .zip that is really something else goes to SharpCompress.
    internal static bool IsZip(string path)
    {
        Span<byte> head = stackalloc byte[4];
        using var stream = File.OpenRead(path);
        return stream.ReadAtLeast(head, 4, throwOnEndOfStream: false) == 4 && head[0] == 'P' && head[1] == 'K'
            && (head[2], head[3]) is (3, 4) or (5, 6) or (7, 8);
    }
}

// What an archive holds, read once and browsed like folders.
public sealed class ArchiveIndex(string archivePath, IReadOnlyList<ArchiveItem> items)
{
    public string ArchivePath { get; } = archivePath;
    public IReadOnlyList<ArchiveItem> Items { get; } = items;
    public bool HasEncrypted => Items.Any(i => i.IsEncrypted);

    // The rows for one folder inside the archive. Folders that only show up in longer names are listed too.
    public List<FileEntry> List(string inner)
    {
        var prefix = inner.Length == 0 ? "" : inner + "/";
        var folders = new Dictionary<string, DateTime?>(StringComparer.Ordinal);
        var rows = new List<FileEntry>();
        foreach (var item in Items)
        {
            if (!item.Key.StartsWith(prefix, StringComparison.Ordinal) || item.Key.Length == prefix.Length) continue;
            var rest = item.Key[prefix.Length..];
            var slash = rest.IndexOf('/');
            if (slash >= 0) folders.TryAdd(rest[..slash], null);
            else if (item.IsFolder) folders[rest] = item.Modified;
            else rows.Add(new FileEntry(rest, PathOf(item.Key), false, item.Size, item.Modified, Key: item.Key, IsEncrypted: item.IsEncrypted));
        }
        rows.AddRange(folders.Select(f => new FileEntry(f.Key, PathOf(prefix + f.Key), true, null, f.Value, Key: prefix + f.Key)));
        return rows;
    }

    public bool HasFolder(string inner) => inner.Length == 0 || Items.Any(i => i.Key == inner && i.IsFolder || i.Key.StartsWith(inner + "/", StringComparison.Ordinal));

    // Everything under the chosen keys: a folder brings all it holds.
    public List<ArchiveItem> Select(IEnumerable<string> keys)
    {
        var chosen = keys.ToList();
        return Items.Where(i => chosen.Any(k => i.Key == k || i.Key.StartsWith(k + "/", StringComparison.Ordinal))).ToList();
    }

    private string PathOf(string key) => Path.Combine(ArchivePath, key.Replace('/', '\\'));
}

public static partial class Archives
{
    // Old zips name files in the DOS code page, which .NET only knows once this is registered.
    static Archives() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static ArchiveIndex Read(string path, string? password = null, CancellationToken token = default)
    {
        var items = new List<ArchiveItem>();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        try
        {
            if (ArchiveFormats.IsDiscImage(path)) items = ReadDisc(path, token);
            else if (ArchiveFormats.IsZip(path))
            {
                using var zip = new ZipFile(path);
                foreach (ZipEntry entry in zip)
                {
                    token.ThrowIfCancellationRequested();
                    var occurrence = Occurrence(seen, entry.Name);
                    if (Clean(entry.Name) is { Length: > 0 } key)
                        items.Add(new ArchiveItem(key, entry.Name, entry.IsDirectory, entry.Size, entry.DateTime, entry.IsCrypted, occurrence));
                }
            }
            else if (!IsEmptyTar(path))
            {
                Each(path, password, (key, entry, _) =>
                {
                    token.ThrowIfCancellationRequested();
                    var raw = entry.Key ?? "";
                    items.Add(new ArchiveItem(key, raw, entry.IsDirectory, entry.Size, entry.LastModifiedTime, entry.IsEncrypted, Occurrence(seen, raw)));
                    return false;
                });
            }
        }
        catch (Exception e) when (Translate(e, password, path) is { } translated) { throw translated; }
        return new ArchiveIndex(path, items);
    }

    // A tar with nothing in it is only its end marker, which SharpCompress can't recognise as a tar.
    private static bool IsEmptyTar(string path)
    {
        var format = WritableFormat(path);
        if (format is not (ArchiveFormat.Tar or ArchiveFormat.TarGz)) return false;
        using var file = File.OpenRead(path);
        using var stream = format == ArchiveFormat.TarGz ? new GZipStream(file, System.IO.Compression.CompressionMode.Decompress) : (Stream)file;
        try
        {
            using var reader = new TarReader(stream);
            return reader.GetNextEntry() == null;
        }
        catch (InvalidDataException) { return false; }
    }

    // Throws ArchivePasswordException unless the password opens the smallest encrypted file among these.
    public static void CheckPassword(string path, string? password, IEnumerable<ArchiveItem> items)
    {
        if (items.Where(i => i.IsEncrypted && !i.IsFolder).MinBy(i => i.Size) is not { } first) return;
        // Found by name and occurrence, as Extract does: a name stored twice can be plain the first time and encrypted the next.
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        try
        {
            if (ArchiveFormats.IsZip(path))
            {
                using var zip = new ZipFile(path) { Password = password };
                ZipEntry? entry = null;
                foreach (ZipEntry candidate in zip)
                    if (Occurrence(seen, candidate.Name) == first.Occurrence && candidate.Name == first.Raw) { entry = candidate; break; }
                if (entry == null) throw new IOException($"{first.Key} is no longer in the archive.");
                using var stream = zip.GetInputStream(entry);
                // ZipCrypto checks only one byte of the password, so 1 in 256 wrong ones get past it.
                // The file's checksum catches those. AES checks its own and leaves the checksum out.
                var crc = new ICSharpCode.SharpZipLib.Checksum.Crc32();
                var buffer = new byte[81920];
                int read;
                // What a wrong password that got past the check decrypts to is noise, and the inflater can trip
                // over noise with errors of its own before the checksum gets a say.
                try { while ((read = stream.Read(buffer)) > 0) crc.Update(new ArraySegment<byte>(buffer, 0, read)); }
                catch (Exception e) when (!string.IsNullOrEmpty(password) && e is IndexOutOfRangeException or ArgumentOutOfRangeException or InvalidDataException)
                {
                    throw new ArchivePasswordException(true, $"That password doesn't open {Path.GetFileName(path)}, or the archive is damaged.");
                }
                if (entry.AESKeySize == 0 && crc.Value != entry.Crc)
                    throw new ArchivePasswordException(!string.IsNullOrEmpty(password), $"That password doesn't open {Path.GetFileName(path)}, or the archive is damaged.");
            }
            else
            {
                Each(path, password, (_, entry, open) =>
                {
                    var raw = entry.Key ?? "";
                    if (Occurrence(seen, raw) != first.Occurrence || raw != first.Raw) return false;
                    using var stream = open();
                    stream.ReadByte();
                    return true;
                });
            }
        }
        catch (ICSharpCode.SharpZipLib.SharpZipBaseException) when (!string.IsNullOrEmpty(password))
        {
            throw new ArchivePasswordException(true, $"That password doesn't open {Path.GetFileName(path)}, or the archive is damaged.");
        }
        catch (Exception e) when (Translate(e, password, path) is { } translated) { throw translated; }
    }

    // Writes the chosen items into destination, keeping their folders below innerBase.
    public static void Extract(string path, string? password, IReadOnlyList<ArchiveItem> items, string innerBase, string destination, Operation op)
    {
        Directory.CreateDirectory(destination);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        var files = items.Where(i => !i.IsFolder).ToList();
        op.FilesTotal = files.Count;
        op.BytesTotal = files.Sum(i => i.Size);
        // Every name is looked at before anything is written: one that climbs out, or that would go through a link
        // or a mounted drive below the destination, stops it all here. Each is looked at again as it is written.
        foreach (var item in items)
        {
            op.Token.ThrowIfCancellationRequested();
            var target = Target(destination, innerBase, item.Key);
            Below(root, item.IsFolder ? target : Path.GetDirectoryName(target)!, create: false);
            if (!item.IsFolder) NotAFolder(target, item.Key);
        }
        foreach (var folder in items.Where(i => i.IsFolder)) Below(root, Target(destination, innerBase, folder.Key), create: true);
        // Entries are matched by name and which time that name came up, so a name stored twice brings out both.
        // The later one then meets the earlier on disk and goes through the conflict rules like any other file.
        var wanted = files.ToDictionary(i => (i.Raw, i.Occurrence));
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        try
        {
            if (ArchiveFormats.IsDiscImage(path))
                ExtractDisc(path, wanted, (item, open) => WriteFile(item, root, Target(destination, innerBase, item.Key), open, op), op.Token);
            else if (ArchiveFormats.IsZip(path))
            {
                using var zip = new ZipFile(path) { Password = password };
                foreach (ZipEntry entry in zip)
                {
                    if (wanted.Count == 0) break;
                    op.Token.ThrowIfCancellationRequested();
                    if (!wanted.Remove((entry.Name, Occurrence(seen, entry.Name)), out var item)) continue;
                    WriteFile(item, root, Target(destination, innerBase, item.Key), () => zip.GetInputStream(entry), op);
                }
                if (wanted.Count > 0) throw new IOException($"{wanted.Values.First().Key} is no longer in the archive.");
            }
            else
            {
                Each(path, password, (key, entry, open) =>
                {
                    op.Token.ThrowIfCancellationRequested();
                    var occurrence = Occurrence(seen, entry.Key ?? "");
                    if (entry.IsDirectory || entry.Key is not { } raw || !wanted.Remove((raw, occurrence), out var item)) return wanted.Count == 0;
                    WriteFile(item, root, Target(destination, innerBase, key), open, op);
                    return wanted.Count == 0;
                }, solidSafe: true);
            }
        }
        catch (Exception e) when (Translate(e, password, path) is { } translated) { throw translated; }
    }

    // Builds the archive beside its final name and moves it there once it is whole.
    public static void Create(string destination, IReadOnlyList<string> sources, ArchiveOptions options, Operation op)
    {
        var entries = Gather(sources, op);
        op.FilesTotal = entries.Count(e => e.File != null);
        op.BytesTotal = entries.Sum(e => e.File?.Length ?? 0);
        var temp = destination + "." + Guid.NewGuid().ToString("N")[..8] + ".partial";
        try
        {
            if (options.Format == ArchiveFormat.Zip) WriteZip(temp, entries, options, op);
            else WriteTar(temp, entries, options, op);
            File.Move(temp, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private sealed record Source(string Name, FileInfo? File, DateTime Modified);

    // Names are relative to each source's own folder, so selected items sit at the top of the archive.
    // A link, to a file or a folder, stops it all before anything is written: following it would pack (and on
    // a move, delete) what it leads to, and leaving it out would lose it when the originals are deleted.
    private static List<Source> Gather(IReadOnlyList<string> sources, Operation op)
    {
        var all = new List<Source>();
        foreach (var source in sources)
        {
            op.Token.ThrowIfCancellationRequested();
            if (File.Exists(source))
            {
                var file = new FileInfo(source);
                if (FileOperations.IsLink(file)) throw LinkRefused(file);
                all.Add(new Source(file.Name, file, file.LastWriteTime));
                continue;
            }
            var root = new DirectoryInfo(source);
            if (FileOperations.IsLink(root)) throw LinkRefused(root);
            all.Add(new Source(root.Name + "/", null, root.LastWriteTime));
            foreach (var info in FileOperations.Walk(root, op.Token, folder =>
                throw new IOException($"{folder.FullName} couldn't be read, so the archive was not changed.")))
            {
                if (FileOperations.IsLink(info)) throw LinkRefused(info);
                var name = root.Name + "/" + Path.GetRelativePath(root.FullName, info.FullName).Replace('\\', '/');
                all.Add(info is FileInfo file ? new Source(name, file, file.LastWriteTime) : new Source(name + "/", null, info.LastWriteTime));
            }
        }
        return all;
    }

    private static IOException LinkRefused(FileSystemInfo link) =>
        new($"{link.FullName} is a link ({link.LinkTarget}). Archives can't hold links yet, so nothing was changed. " +
            "Copying and moving between folders on disk keeps links as links.");

    private static void WriteZip(string temp, List<Source> entries, ArchiveOptions options, Operation op)
    {
        using var stream = File.Create(temp);
        using var zip = new ZipOutputStream(stream);
        zip.SetLevel(Math.Clamp(options.Level, 0, 9));
        var encrypted = !string.IsNullOrEmpty(options.Password);
        if (encrypted) zip.Password = options.Password;
        WriteZipEntries(zip, entries, encrypted && options.Encryption == ZipEncryption.Aes256, op);
        zip.Finish();
    }

    private static void WriteZipEntries(ZipOutputStream zip, IEnumerable<Source> entries, bool aes, Operation op)
    {
        foreach (var source in entries)
        {
            op.Token.ThrowIfCancellationRequested();
            var entry = new ZipEntry(source.Name) { DateTime = source.Modified, IsUnicodeText = true };
            if (source.File == null)
            {
                zip.PutNextEntry(entry);
                zip.CloseEntry();
                continue;
            }
            op.Starting(source.File.Name);
            entry.Size = source.File.Length;
            if (aes) entry.AESKeySize = 256;
            zip.PutNextEntry(entry);
            using (var input = source.File.OpenRead()) op.Pump(input, zip);
            zip.CloseEntry();
            op.FileDone();
        }
    }

    private static void WriteTar(string temp, List<Source> entries, ArchiveOptions options, Operation op)
    {
        using var file = File.Create(temp);
        using var stream = options.Format == ArchiveFormat.TarGz ? new GZipStream(file, Level(options.Level)) : (Stream)file;
        using var tar = new TarWriter(stream, TarEntryFormat.Pax);
        WriteTarEntries(tar, entries, op);
        // With nothing to write TarWriter writes no bytes at all; other tools want the end marker to call it a tar.
        if (entries.Count == 0) stream.Write(new byte[1024]);
    }

    private static void WriteTarEntries(TarWriter tar, IEnumerable<Source> entries, Operation op)
    {
        foreach (var source in entries)
        {
            op.Token.ThrowIfCancellationRequested();
            if (source.File == null)
            {
                tar.WriteEntry(new PaxTarEntry(TarEntryType.Directory, source.Name) { ModificationTime = source.Modified });
                continue;
            }
            op.Starting(source.File.Name);
            using var input = new ProgressStream(source.File.OpenRead(), op);
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, source.Name) { ModificationTime = source.Modified, DataStream = input });
            op.FileDone();
        }
    }

    private static CompressionLevel Level(int level) => level switch
    {
        <= 0 => CompressionLevel.NoCompression,
        <= 3 => CompressionLevel.Fastest,
        <= 6 => CompressionLevel.Optimal,
        _ => CompressionLevel.SmallestSize
    };

    // Goes through every entry of a non-zip archive until visit returns true. The random-access reader is tried
    // first; compressed tars (.tar.gz and friends) only open as a stream. Solid archives are read front to back,
    // because opening entries one by one would unpack everything before each of them again.
    private static void Each(string path, string? password, Func<string, SharpCompress.Common.IEntry, Func<Stream>, bool> visit, bool solidSafe = false)
    {
        var options = new ReaderOptions { Password = password };
        IArchive? archive = null;
        try { archive = ArchiveFactory.OpenArchive(path, options); }
        catch (Exception e) when (e is SharpCompress.Common.ArchiveOperationException or SharpCompress.Common.InvalidFormatException) { }
        if (archive != null)
        {
            using (archive)
            {
                if (!solidSafe || !archive.IsSolid)
                {
                    foreach (var entry in archive.Entries)
                        if (visit(KeyOf(entry, path), entry, entry.OpenEntryStream)) return;
                    return;
                }
                using var solid = archive.ExtractAllEntries();
                while (solid.MoveToNextEntry())
                    if (visit(KeyOf(solid.Entry, path), solid.Entry, solid.OpenEntryStream)) return;
            }
            return;
        }
        using var stream = File.OpenRead(path);
        using var reader = ReaderFactory.OpenReader(stream, options);
        while (reader.MoveToNextEntry())
            if (visit(KeyOf(reader.Entry, path), reader.Entry, reader.OpenEntryStream)) return;
    }

    // A lone .gz holds one file with no name of its own: it takes the archive's name without .gz.
    private static string KeyOf(SharpCompress.Common.IEntry entry, string path) =>
        Clean(entry.Key ?? "") is { Length: > 0 } key ? key : Path.GetFileNameWithoutExtension(path);

    // How many times this name has come up before, counting this one in for next time.
    private static int Occurrence(Dictionary<string, int> seen, string raw)
    {
        seen.TryGetValue(raw, out var count);
        seen[raw] = count + 1;
        return count;
    }

    private static string Clean(string name)
    {
        var parts = name.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p is not ("." or ".."));
        return string.Join('/', parts);
    }

    // Where an entry lands. A name that climbs out with .. or a drive letter is refused rather than written somewhere else.
    private static string Target(string destination, string innerBase, string key)
    {
        var relative = innerBase.Length > 0 && key.StartsWith(innerBase + "/", StringComparison.Ordinal) ? key[(innerBase.Length + 1)..] : key;
        var full = Path.GetFullPath(Path.Combine(destination, relative.Replace('/', '\\')));
        var root = Path.GetFullPath(destination);
        if (!PathRules.IsSameOrDescendant(full, Path.TrimEndingDirectorySeparator(root)) || relative.Split('/').Contains(".."))
            throw new IOException($"The archive has an unsafe name ({key}), so nothing more was taken out.");
        return full;
    }

    // Each folder from just below root down to folder, made where missing when create is set. One that is a link or a
    // mounted drive would send what's written below it somewhere else, so it stops the extraction before anything goes
    // through it. Root itself may be one: that's the folder the person chose. Pasting from the clipboard uses it too.
    internal static void Below(string root, string folder, bool create, string doing = "extracting", string done = "taken out")
    {
        var relative = Path.GetRelativePath(root, folder);
        if (relative == ".") return;
        var path = root;
        foreach (var part in relative.Split(Path.DirectorySeparatorChar))
        {
            path = Path.Combine(path, part);
            if (create && Links.AttributesOf(path) == null) Directory.CreateDirectory(path);
            if (Links.AttributesOf(path) is { } there && there.HasFlag(FileAttributes.ReparsePoint) && Links.Read(path) != null)
                throw new IOException($"{path} is a link or a mounted drive, and {doing} through it would write somewhere else, " +
                    $"so nothing {(create ? "more " : "")}was {done}.");
        }
    }

    // A folder, or a link to one, where a file would go is never replaced or written into.
    internal static void NotAFolder(string target, string key, string done = "taken out")
    {
        if (Links.AttributesOf(target) is { } there && there.HasFlag(FileAttributes.Directory))
            throw new IOException($"{target} is a folder{(there.HasFlag(FileAttributes.ReparsePoint) ? " or a link" : "")}, so {key} can't be {done} there.");
    }

    private static void WriteFile(ArchiveItem item, string root, string target, Func<Stream> open, Operation op)
    {
        Below(root, Path.GetDirectoryName(target)!, create: false);
        NotAFolder(target, item.Key);
        // A file, or a link to one (even a broken one), asks. Replacing it replaces that entry itself; where a link leads isn't touched.
        if (File.Exists(target))
        {
            var existing = new FileInfo(target);
            var decided = op.Decide(new ConflictInfo(target, Path.GetFileName(target), item.Size, item.Modified, existing.Length, existing.LastWriteTime));
            if (decided == null)
            {
                op.Bytes(item.Size);
                op.FileDone();
                return;
            }
            target = decided;
        }
        op.Starting(Path.GetFileName(target));
        // Looked at again as the folders are made, right before the write.
        Below(root, Path.GetDirectoryName(target)!, create: true);
        NotAFolder(target, item.Key);
        // Written beside the target and swapped in only once whole, so a failure, a wrong password or Cancel
        // leaves the file that was there as it was.
        var temp = TempBeside(target);
        try
        {
            using (var input = open())
            using (var output = new FileStream(temp, FileMode.CreateNew)) op.Pump(input, output);
            if (item.Modified is { } modified) File.SetLastWriteTime(temp, modified);
            // Pump checks only before each write, so Cancel after the last block (or on an empty entry) is caught here.
            op.Token.ThrowIfCancellationRequested();
            // A link in the way is replaced as itself; its target's attributes aren't touched.
            if (File.Exists(target)) Links.SetOwnAttributes(target, FileAttributes.Normal);
            File.Move(temp, target, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        op.FileDone();
    }

    // Library errors in plain words. Null leaves the exception as it is.
    private static Exception? Translate(Exception e, string? password, string path)
    {
        var name = Path.GetFileName(path);
        if (e is OperationCanceledException or ArchivePasswordException) return null;
        var message = e.Message;
        var aboutPassword = e is SharpCompress.Common.CryptographicException
            || e is ZipException && message.Contains("password", StringComparison.OrdinalIgnoreCase)
            || e is SharpCompress.Common.InvalidFormatException && message.Contains("AES", StringComparison.Ordinal);
        if (aboutPassword || password != null && e is SharpCompress.Common.SharpCompressException)
            return string.IsNullOrEmpty(password)
                ? new ArchivePasswordException(false, $"{name} is protected by a password.")
                : new ArchivePasswordException(true, $"That password doesn't open {name}, or the archive is damaged.");
        if (e is ZipException or SharpCompress.Common.SharpCompressException or InvalidDataException or EndOfStreamException)
            return new IOException($"Couldn't read {name}: {message}", e);
        return null;
    }

    // Reports progress and honors Cancel for writers that pull from a stream themselves.
    private sealed class ProgressStream(Stream inner, Operation op, bool countFile = false) : Stream
    {
        private bool _counted;

        public override int Read(byte[] buffer, int offset, int count)
        {
            op.Token.ThrowIfCancellationRequested();
            var read = inner.Read(buffer, offset, count);
            op.Bytes(read, copied: true);
            if (countFile && !_counted && inner.Position == inner.Length)
            {
                _counted = true;
                op.FileDone();
            }
            return read;
        }
        // Seekable like the file under it, so the tar writer can read the length up front.
        public override bool CanRead => true;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
