using System.Runtime.Versioning;
using Microsoft.Win32;

namespace SplitPersonality.Tests;

// Against a throwaway key, never this user's real Software\Classes.
[SupportedOSPlatform("windows")]
public sealed class ExplorerIntegrationTests : IDisposable
{
    private readonly string _path = @"Software\SplitPersonalityTests\" + Guid.NewGuid().ToString("N");
    private readonly RegistryKey _root;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "sp-explorer-" + Guid.NewGuid().ToString("N"));
    private readonly string _helper;

    public ExplorerIntegrationTests()
    {
        _root = Registry.CurrentUser.CreateSubKey(_path);
        Directory.CreateDirectory(_folder);
        _helper = Path.Combine(_folder, "SplitPersonalityOpen.exe");
        File.WriteAllText(_helper, "");
    }

    public void Dispose()
    {
        _root.Dispose();
        Registry.CurrentUser.DeleteSubKeyTree(_path, throwOnMissingSubKey: false);
        // The parent goes too once the last test using it is done; one still running keeps it.
        try { Registry.CurrentUser.DeleteSubKey(@"Software\SplitPersonalityTests", throwOnMissingSubKey: false); }
        catch (InvalidOperationException) { }
        Directory.Delete(_folder, true);
    }

    private string? Default(string name, string? sub = null)
    {
        using var key = _root.OpenSubKey($@"Software\Classes\{name}\shell" + (sub == null ? "" : "\\" + sub));
        return key?.GetValue("") as string;
    }

    [Fact]
    public void TurningOnPointsFoldersAndDrivesAtTheHelper()
    {
        var integration = new ExplorerIntegration(_root, _helper);
        Assert.False(integration.IsOn);
        integration.TurnOn();
        Assert.True(integration.IsOn);
        Assert.False(integration.NeedsRepair);
        foreach (var name in new[] { "Folder", "Directory", "Drive" })
        {
            Assert.Equal("SplitPersonality", Default(name));
            Assert.Equal($"\"{_helper}\" \"%1\"", Default(name, @"SplitPersonality\command"));
        }
        // Archives Explorer would open as folders come too, naming their class to be handed back to.
        foreach (var name in new[] { "CompressedFolder", "ArchiveFolder" })
        {
            Assert.Equal("SplitPersonality", Default(name));
            Assert.Equal($"\"{_helper}\" \"%1\" \"{name}\"", Default(name, @"SplitPersonality\command"));
        }
    }

    [Fact]
    public void WinEStartsAtSignInAndGoesAwayWithExplorerReplacement()
    {
        const string run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string name = "Split Personality Win+E";
        var integration = new ExplorerIntegration(_root, _helper);
        integration.TurnOn();
        using var startup = _root.OpenSubKey(run, writable: true)!;
        Assert.Equal($"\"{_helper}\" --win-e", startup.GetValue(name));
        startup.DeleteValue(name);
        Assert.True(integration.NeedsRepair);
        integration.TurnOn();
        Assert.False(integration.NeedsRepair);
        startup.SetValue("Other", "other.exe");
        integration.TurnOff();
        Assert.Null(startup.GetValue(name));
        Assert.Equal("other.exe", startup.GetValue("Other"));
        Assert.False(integration.NeedsRepair);
    }

    [Fact]
    public void TurnedOnBeforeArchivesItTakesThemOnRepair()
    {
        var integration = new ExplorerIntegration(_root, _helper);
        integration.TurnOn();
        _root.DeleteSubKeyTree(@"Software\Classes\ArchiveFolder");
        Assert.True(integration.NeedsRepair);
        integration.TurnOn();
        Assert.False(integration.NeedsRepair);
    }

    [Fact]
    public void TurningOffLeavesNothingBehind()
    {
        var integration = new ExplorerIntegration(_root, _helper);
        integration.TurnOn();
        integration.TurnOff();
        Assert.False(integration.IsOn);
        using var classes = _root.OpenSubKey(@"Software\Classes");
        foreach (var name in new[] { "Folder", "Directory", "Drive", "CompressedFolder", "ArchiveFolder" })
        {
            using var key = classes!.OpenSubKey(name);
            // The class keys stay (cheap and harmless); their shell keys, made only for this, go.
            Assert.Null(key?.OpenSubKey("shell"));
        }
    }

    [Fact]
    public void AnotherDefaultIsPutBack()
    {
        using (var shell = _root.CreateSubKey(@"Software\Classes\Directory\shell"))
        {
            shell.SetValue("", "OtherTool");
            shell.CreateSubKey(@"OtherTool\command").SetValue("", "other.exe \"%1\"");
        }
        var integration = new ExplorerIntegration(_root, _helper);
        integration.TurnOn();
        // Turning on twice doesn't lose what was there first.
        integration.TurnOn();
        Assert.Equal("SplitPersonality", Default("Directory"));
        integration.TurnOff();
        Assert.Equal("OtherTool", Default("Directory"));
        Assert.Equal("other.exe \"%1\"", Default("Directory", @"OtherTool\command"));
        using var shellAfter = _root.OpenSubKey(@"Software\Classes\Directory\shell");
        Assert.Null(shellAfter!.GetValue("SplitPersonalityPrevious"));
    }

    [Fact]
    public void AMovedAppNeedsRepair()
    {
        new ExplorerIntegration(_root, _helper).TurnOn();
        var moved = Path.Combine(_folder, "moved", "SplitPersonalityOpen.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
        File.WriteAllText(moved, "");
        var there = new ExplorerIntegration(_root, moved);
        // While the first one's still there, it stays in charge.
        Assert.False(there.NeedsRepair);
        File.Delete(_helper);
        Assert.True(there.NeedsRepair);
        there.TurnOn();
        Assert.False(there.NeedsRepair);
        Assert.Equal($"\"{moved}\" \"%1\"", Default("Folder", @"SplitPersonality\command"));
    }

    [Fact]
    public void PluggedInDrivesOpenHereInsteadOfExplorersOpenFolder()
    {
        const string autoPlay = @"Software\Microsoft\Windows\CurrentVersion\Explorer\AutoplayHandlers";
        string? Chosen(string name)
        {
            using var key = _root.OpenSubKey($@"{autoPlay}\UserChosenExecuteHandlers\{name}");
            return key?.GetValue("") as string;
        }
        using (var storage = _root.CreateSubKey($@"{autoPlay}\UserChosenExecuteHandlers\StorageOnArrival")) storage.SetValue("", "MSOpenFolder");
        using (var mixed = _root.CreateSubKey($@"{autoPlay}\UserChosenExecuteHandlers\MixedContentOnArrival")) mixed.SetValue("", "MSTakeNoAction");
        var integration = new ExplorerIntegration(_root, _helper);
        integration.TurnOn();
        Assert.Equal("SplitPersonalityOpenFolder", Chosen("StorageOnArrival"));
        // Any other choice is theirs.
        Assert.Equal("MSTakeNoAction", Chosen("MixedContentOnArrival"));
        using (var command = _root.OpenSubKey(@"Software\Classes\SplitPersonality.AutoPlay\shell\open\command"))
            Assert.Equal($"\"{_helper}\" \"AutoPlay\" \"%1\"", command!.GetValue(""));

        // Turned on before this, it gets it on repair.
        _root.DeleteSubKeyTree($@"{autoPlay}\Handlers\SplitPersonalityOpenFolder");
        Assert.True(integration.NeedsRepair);
        integration.TurnOn();
        Assert.False(integration.NeedsRepair);

        integration.TurnOff();
        Assert.Equal("MSOpenFolder", Chosen("StorageOnArrival"));
        Assert.Null(_root.OpenSubKey($@"{autoPlay}\Handlers\SplitPersonalityOpenFolder"));
        Assert.Null(_root.OpenSubKey(@"Software\Classes\SplitPersonality.AutoPlay"));
    }

    [Fact]
    public void ItWontTurnOnWithoutTheHelper()
    {
        var integration = new ExplorerIntegration(_root, Path.Combine(_folder, "missing.exe"));
        Assert.Throws<FileNotFoundException>(integration.TurnOn);
        Assert.False(integration.IsOn);
    }
}
