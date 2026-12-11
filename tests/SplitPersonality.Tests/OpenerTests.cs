namespace SplitPersonality.Tests;

// What SplitPersonalityOpen.exe hands to Split Personality, and what it leaves to File Explorer (null).
public class OpenerTests
{
    private static string? Target(string argument) => global::Program.Target(argument);

    [Fact]
    public void RealFoldersAndDrivesComeHere()
    {
        var temp = Path.GetTempPath().TrimEnd('\\');
        Assert.Equal(temp, Target(temp));
        Assert.Equal(temp, Target($"\"{temp}\""));
        Assert.Equal(@"C:\", Target(@"C:\"));
    }

    // What Windows' command line makes of "C:\" and other paths ending in a backslash.
    [Theory]
    [InlineData("C:\"", @"C:\")]
    [InlineData("D:\\Music\"", @"D:\Music\")]
    [InlineData(@"C:\Temp", @"C:\Temp")]
    [InlineData("::{645FF040-5081-101B-9F08-00AA002F954E}", "::{645FF040-5081-101B-9F08-00AA002F954E}")]
    public void ABackslashThatAteItsQuoteIsPutBack(string argument, string repaired) =>
        Assert.Equal(repaired, global::Program.Repair(argument));

    [Theory]
    [InlineData("")]
    [InlineData("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}")]
    [InlineData("shell:::{20d04fe0-3aea-1069-a2d8-08002b30309d}")]
    [InlineData("::{F874310E-B6B7-47DC-BC84-B9E6B38F5903}")]
    public void WinEAndThisPCShowTheDrives(string argument) => Assert.Equal("Computer", Target(argument));

    [Theory]
    [InlineData("::{645FF040-5081-101B-9F08-00AA002F954E}")] // Recycle Bin
    [InlineData("::{26EE0668-A00A-44D7-9371-BEB064C98683}\\0")] // Control Panel
    [InlineData(@"C:\No such folder 7f3a")]
    [InlineData(@"relative\path")]
    [InlineData("bad|name")]
    public void EverythingElseGoesToExplorer(string argument) => Assert.Null(Target(argument));

    // Split Personality's lock says it's running, without waiting on its pipe.
    [Fact]
    public void ARunningCopyIsFoundByItsLock()
    {
        var name = "SplitPersonality-test-" + Guid.NewGuid().ToString("N");
        Assert.False(global::Program.IsRunning(name));
        using (new Mutex(false, name)) Assert.True(global::Program.IsRunning(name));
        Assert.False(global::Program.IsRunning(name));
    }

    [Theory]
    [InlineData("{\"RunAsAdministrator\":true}", true)]
    [InlineData("{\n  \"RunAsAdministrator\" : true\n}", true)]
    [InlineData("{\"RunAsAdministrator\":false}", false)]
    [InlineData("{}", false)]
    public void TheAdministratorSettingIsReadFromTheFile(string json, bool wanted)
    {
        var file = Path.Combine(Path.GetTempPath(), "sp-opener-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(file, json);
        try { Assert.Equal(wanted, global::Program.WantsAdministrator(file)); }
        finally { File.Delete(file); }
        Assert.False(global::Program.WantsAdministrator(file));
    }

    [Fact]
    public void ArchivesGoToSplitPersonalityUnlessItLeavesThemOut()
    {
        var folder = Path.Combine(Path.GetTempPath(), "sp-opener-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var zip = Path.Combine(folder, "pack.zip");
            File.WriteAllText(zip, "");
            var settings = Path.Combine(folder, "settings.json");
            File.WriteAllText(settings, "{}");
            Assert.Equal(zip, global::Program.ArchiveTarget($"\"{zip}\"", settings));
            Assert.Null(global::Program.ArchiveTarget(Path.Combine(folder, "gone.zip"), settings));
            Assert.Null(global::Program.ArchiveTarget("pack.zip", settings));
            File.WriteAllText(settings, "{\"Archives\":{\"OpenAsFolders\": false}}");
            Assert.Null(global::Program.ArchiveTarget(zip, settings));
        }
        finally { Directory.Delete(folder, true); }
    }

    // The flag the opener passes when the prompt was turned down is the one Split Personality looks for.
    [Fact]
    public void TheNoElevateFlagMatches() => Assert.Equal(global::Program.NoElevate, SplitPersonality.Program.NoElevate);
}
