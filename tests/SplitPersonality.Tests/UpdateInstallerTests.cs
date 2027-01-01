using System.IO.Compression;
using SplitPersonality.Core;

namespace SplitPersonality.Tests;

public sealed class UpdateInstallerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "SplitPersonality-update-test-" + Guid.NewGuid().ToString("N"));
    private string App => Path.Combine(_root, "app");

    private string Write(string relative, string text)
    {
        var path = Path.Combine(App, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private string Release(params string[] names)
    {
        var zip = Path.Combine(_root, "release.zip");
        using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
        foreach (var name in names)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write("new");
        }
        return zip;
    }

    [Theory]
    [InlineData("foo/../backup/x")]
    [InlineData("foo/../SplitPersonality.exe")]
    [InlineData(@"foo\..\backup\x")]
    [InlineData("foo/./x")]
    [InlineData("foo//x")]
    [InlineData("foo/x:stream")]
    [InlineData("backup./x")]
    public void InvalidPathsLeaveTheInstallationAndBackupAlone(string entry)
    {
        var app = Write("SplitPersonality.exe", "old");
        var backup = Write("backup/previous/file", "older");
        var zip = Release(entry);
        Assert.Throws<IOException>(() => UpdateInstaller.Install(zip, App, "1.0.0"));
        Assert.Equal("old", File.ReadAllText(app));
        Assert.Equal("older", File.ReadAllText(backup));
    }

    [Fact]
    public void InstallReplacesAppFilesKeepsOtherFilesAndOnlyTheLastBackup()
    {
        Write("SplitPersonality.exe", "old");
        Write("licenses/old.txt", "old");
        Write("Notes/mine.txt", "mine");
        Write("backup/0.9.0/SplitPersonality.exe", "older");
        var zip = Release("SplitPersonality.exe", "licenses/new.txt", "Added.dll");

        UpdateInstaller.Install(zip, App, "1.0.0");

        Assert.Equal("new", File.ReadAllText(Path.Combine(App, "SplitPersonality.exe")));
        Assert.Equal("new", File.ReadAllText(Path.Combine(App, "licenses", "new.txt")));
        Assert.Equal("new", File.ReadAllText(Path.Combine(App, "Added.dll")));
        Assert.False(File.Exists(Path.Combine(App, "licenses", "old.txt")));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(App, "Notes", "mine.txt")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(App, "backup", "1.0.0", "SplitPersonality.exe")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(App, "backup", "1.0.0", "licenses", "old.txt")));
        Assert.False(Directory.Exists(Path.Combine(App, "backup", "0.9.0")));
    }

    [Fact]
    public void FailedInstallPutsThePreviousVersionBack()
    {
        Write("SplitPersonality.exe", "old");
        var locked = Write("Locked.dll", "old");
        var zip = Release("SplitPersonality.exe", "Locked.dll", "Added.dll");

        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<IOException>(() => UpdateInstaller.Install(zip, App, "1.0.0"));

        Assert.Equal("old", File.ReadAllText(Path.Combine(App, "SplitPersonality.exe")));
        Assert.Equal("old", File.ReadAllText(locked));
        Assert.False(File.Exists(Path.Combine(App, "Added.dll")));
    }

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
