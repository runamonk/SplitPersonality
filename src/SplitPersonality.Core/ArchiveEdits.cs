using System.Formats.Tar;
using System.Text;
using ICSharpCode.SharpZipLib.Zip;
using CompressionLevel = System.IO.Compression.CompressionLevel;
using CompressionMode = System.IO.Compression.CompressionMode;
using GZipStream = System.IO.Compression.GZipStream;

namespace SplitPersonality.Core;

// Changing archives that already exist. Zip and tar (plain or gzipped) can be changed; 7z, rar and the rest
// can only be read, because nothing free and managed writes them.
public static partial class Archives
{
    // Null when the archive can be read but not changed.
    public static ArchiveFormat? WritableFormat(string path)
    {
        try
        {
            if (ArchiveFormats.IsZip(path)) return ArchiveFormat.Zip;
            // An image starts with zeros, which would pass for an empty tar.
            if (ArchiveFormats.IsDiscImage(path)) return null;
            using var file = File.OpenRead(path);
            Span<byte> head = stackalloc byte[2];
            if (file.ReadAtLeast(head, 2, throwOnEndOfStream: false) < 2) return null;
            file.Position = 0;
            if (head[0] != 0x1F || head[1] != 0x8B) return IsTar(file) ? ArchiveFormat.Tar : null;
            // A gzip that isn't a tar inside is a single packed file, and stays read-only.
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            return IsTar(gzip) ? ArchiveFormat.TarGz : null;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }

    private static bool IsTar(Stream stream)
    {
        var block = new byte[512];
        // An empty tar is only its end marker: zeros.
        return stream.ReadAtLeast(block, 512, throwOnEndOfStream: false) == 512
            && (Encoding.ASCII.GetString(block, 257, 5) == "ustar" || block.All(b => b == 0));
    }

    // Puts files and folders from disk into the archive's folder inner ("" for the top). In a password-protected
    // archive the new files get the same password. A name that is already there goes through the conflict rules.
    public static void Add(string path, string? password, string inner, IReadOnlyList<string> sources, Operation op)
    {
        var format = Editable(path);
        if (sources.Any(s => PathRules.IsSameOrDescendant(path, s)))
            throw new IOException($"{Path.GetFileName(path)} can't go inside itself.");
        var existing = Read(path, password, op.Token).Items;
        var encrypted = existing.Any(i => i.IsEncrypted);
        if (encrypted && string.IsNullOrEmpty(password)) throw new ArchivePasswordException(false, $"{Path.GetFileName(path)} is protected by a password.");
        // Every name the archive will have: its files, the files on their way in, and every folder,
        // named or only there because of the names below it.
        var files = existing.Where(i => !i.IsFolder).GroupBy(i => i.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var incoming = new Dictionary<string, Source>(StringComparer.Ordinal);
        var folders = new HashSet<string>(StringComparer.Ordinal);
        string ParentOf(string key) => key.LastIndexOf('/') is var slash and >= 0 ? key[..slash] : "";
        void MarkFolder(string key)
        {
            while (key.Length > 0 && folders.Add(key)) key = ParentOf(key);
        }
        bool Taken(string key) => folders.Contains(key) || files.ContainsKey(key) || incoming.ContainsKey(key);
        foreach (var item in existing) MarkFolder(item.IsFolder ? item.Key : ParentOf(item.Key));
        var prefix = inner.Length == 0 ? "" : inner + "/";
        var adds = new List<Source>();
        var replaced = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in Gather(sources, op))
        {
            var key = prefix + source.Name.TrimEnd('/');
            if (source.File == null)
            {
                if (files.ContainsKey(key) || incoming.ContainsKey(key))
                    throw new IOException($"There's already a file called {Path.GetFileName(key)} in {Path.GetFileName(path)}, so a folder can't have that name.");
                // Folders merge with ones already there.
                if (!folders.Contains(key)) adds.Add(source with { Name = key + "/" });
                MarkFolder(key);
                continue;
            }
            if (folders.Contains(key)) throw new IOException($"There's already a folder called {source.File.Name} in {Path.GetFileName(path)}.");
            // In the way: a file already in the archive, or one added earlier in this same batch, such as
            // two search results with the same name.
            files.TryGetValue(key, out var old);
            incoming.TryGetValue(key, out var earlier);
            if (old != null || earlier != null)
            {
                var target = Path.Combine(path, key.Replace('/', '\\'));
                var decided = op.Decide(new ConflictInfo(target, source.File.Name, source.File.Length, source.Modified,
                    earlier?.File!.Length ?? old!.Size, earlier?.Modified ?? old!.Modified), candidate => Taken(KeyFor(path, candidate)));
                if (decided == null) continue;
                var chosen = KeyFor(path, decided);
                if (chosen == key)
                {
                    // Overwrite: the earlier one from this batch drops out, as it would on disk.
                    if (earlier != null) adds.Remove(earlier);
                    if (old != null) replaced.Add(old.Raw);
                }
                key = chosen;
            }
            var added = source with { Name = key };
            incoming[key] = added;
            MarkFolder(ParentOf(key));
            adds.Add(added);
        }
        op.FilesTotal = adds.Count(a => a.File != null);
        op.BytesTotal = adds.Sum(a => a.File?.Length ?? 0);
        try
        {
            if (format != ArchiveFormat.Zip) RewriteTar(path, format, name => !replaced.Contains(name), adds, op);
            else if (encrypted && HasAes(path)) RewriteZip(path, password!, name => !replaced.Contains(name), adds, op);
            else UpdateZip(path, encrypted ? password : null, zip =>
            {
                foreach (var source in adds)
                {
                    if (source.File == null) zip.AddDirectory(source.Name);
                    else zip.Add(new FileSource(source.File, op), new ZipEntry(source.Name) { DateTime = source.Modified, IsUnicodeText = true });
                }
                // Add replaces a name that is already there; one stored a little differently goes first.
                foreach (var raw in replaced.Where(r => !adds.Any(a => a.Name == r))) zip.Delete(raw);
            });
        }
        catch (Exception e) when (Translate(e, password, path) is { } translated) { throw translated; }
    }

    // Takes the chosen keys out. A folder takes everything below it.
    public static void Delete(string path, IReadOnlyCollection<string> keys, Operation op)
    {
        var format = Editable(path);
        bool Goes(string key) => keys.Any(k => key == k || key.StartsWith(k + "/", StringComparison.Ordinal));
        try
        {
            if (format != ArchiveFormat.Zip) RewriteTar(path, format, raw => !Goes(Clean(raw)), [], op);
            else UpdateZip(path, null, zip =>
            {
                foreach (var entry in zip.Cast<ZipEntry>().Where(e => Goes(Clean(e.Name))).ToList()) zip.Delete(entry);
            });
        }
        catch (Exception e) when (Translate(e, null, path) is { } translated) { throw translated; }
    }

    public static void AddFolder(string path, string key, Operation op)
    {
        var format = Editable(path);
        try
        {
            if (format == ArchiveFormat.Zip) UpdateZip(path, null, zip => zip.AddDirectory(key));
            else RewriteTar(path, format, _ => true, [new Source(key + "/", null, DateTime.Now)], op);
        }
        catch (Exception e) when (Translate(e, null, path) is { } translated) { throw translated; }
    }

    // A change is written beside the archive and swapped in, which would put a plain file where a link was.
    private static ArchiveFormat Editable(string path)
    {
        if (Links.Read(path) != null)
            throw new IOException($"{Path.GetFileName(path)} is a link to an archive somewhere else. Open that archive itself to change it.");
        return WritableFormat(path) ?? throw ReadOnly(path);
    }

    private static IOException ReadOnly(string path) =>
        new($"{Path.GetFileName(path)} can be opened but not changed. Split Personality can change zip and tar archives (.zip, .tar, .tar.gz).");

    // The archive key for a path made up inside it, such as a free name for Keep both.
    private static string KeyFor(string archive, string path) => Path.GetRelativePath(archive, path).Replace('\\', '/');

    private static bool HasAes(string path)
    {
        using var zip = new ZipFile(path);
        return zip.Cast<ZipEntry>().Any(e => e.AESKeySize > 0);
    }

    // Changes a zip in place. The library writes a new copy and only swaps it in once it is whole.
    private static void UpdateZip(string path, string? password, Action<ZipFile> change)
    {
        using var zip = new ZipFile(path);
        if (password != null) zip.Password = password;
        zip.BeginUpdate();
        try
        {
            change(zip);
            zip.CommitUpdate();
        }
        catch
        {
            try { zip.AbortUpdate(); }
            catch (Exception e) when (e is IOException or ZipException) { }
            throw;
        }
    }

    // The library can't add AES-encrypted files in place, so the whole zip is written again,
    // every file with AES-256 and the archive's password.
    private static void RewriteZip(string path, string password, Func<string, bool> keep, List<Source> adds, Operation op)
    {
        var temp = TempBeside(path);
        try
        {
            using (var source = new ZipFile(path) { Password = password })
            using (var file = File.Create(temp))
            using (var zip = new ZipOutputStream(file) { Password = password })
            {
                foreach (ZipEntry old in source)
                {
                    op.Token.ThrowIfCancellationRequested();
                    if (!keep(old.Name)) continue;
                    var entry = new ZipEntry(old.Name) { DateTime = old.DateTime, IsUnicodeText = true };
                    if (!old.IsDirectory)
                    {
                        entry.Size = old.Size;
                        entry.AESKeySize = 256;
                    }
                    zip.PutNextEntry(entry);
                    if (!old.IsDirectory)
                        using (var input = source.GetInputStream(old)) input.CopyTo(zip);
                    zip.CloseEntry();
                }
                WriteZipEntries(zip, adds, aes: true, op);
                zip.Finish();
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    // Tars can't be changed in place: the kept entries and the new ones go into a fresh copy. It is written
    // to a plain tar first, because entries read from a gzip stream can only be copied into a seekable file.
    private static void RewriteTar(string path, ArchiveFormat format, Func<string, bool> keep, List<Source> adds, Operation op)
    {
        var plain = TempBeside(path);
        var packed = TempBeside(path);
        try
        {
            using (var input = File.OpenRead(path))
            using (var unpacked = format == ArchiveFormat.TarGz ? new GZipStream(input, CompressionMode.Decompress) : (Stream)input)
            using (var reader = new TarReader(unpacked))
            using (var output = File.Create(plain))
            using (var writer = new TarWriter(output, TarEntryFormat.Pax))
            {
                while (reader.GetNextEntry() is { } entry)
                {
                    op.Token.ThrowIfCancellationRequested();
                    if (keep(entry.Name)) writer.WriteEntry(entry);
                }
                WriteTarEntries(writer, adds, op);
            }
            if (format == ArchiveFormat.TarGz)
            {
                using (var input = File.OpenRead(plain))
                using (var output = File.Create(packed))
                using (var gzip = new GZipStream(output, CompressionLevel.Optimal)) input.CopyTo(gzip);
                File.Move(packed, path, overwrite: true);
            }
            else File.Move(plain, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(plain)) File.Delete(plain);
            if (File.Exists(packed)) File.Delete(packed);
        }
    }

    // A short name of its own in the same folder, so a file whose name is already as long as Windows allows still has room.
    internal static string TempBeside(string path) => Path.Combine(Path.GetDirectoryName(path)!, Guid.NewGuid().ToString("N") + ".partial");

    // A file for the zip library to read when it writes the update, with progress and Cancel.
    private sealed class FileSource(FileInfo file, Operation op) : IStaticDataSource
    {
        public Stream GetSource()
        {
            op.Starting(file.Name);
            return new ProgressStream(file.OpenRead(), op, countFile: true);
        }
    }
}
