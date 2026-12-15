using SplitPersonality.Core;

namespace SplitPersonality.Tests;

public class SettingsTransferTests
{
    private static readonly CustomCommand Bash = new("abc", "Bash", "bash.exe");
    private static readonly string Themes = ThemeCatalog.Serialize(AppThemes.All);

    private static AppSettings There() => new(ColorTheme: "Nord", WindowX: 10, WindowWidth: 900, WindowMaximized: true,
        Left: new PanelState(@"C:\There"), RightActive: true, LeftShare: 0.3, RecentFolders: [@"C:\There"],
        Updates: new UpdateSettings(CheckOnStartup: false, EveryDays: 7, LastCheckUtc: new DateTime(2026, 1, 1)),
        Startup: new StartupSettings(false, @"D:\Work", @"E:\Music"),
        Display: new DisplaySettings(ShowHidden: true, Toolbar: ["Back", "Command:abc"]),
        Operations: new OperationSettings(ConfirmDelete: false),
        Favorites: [@"D:\Work"], Commands: [Bash]);

    private static AppSettings Here() => new(ColorTheme: "Light", WindowX: 500, WindowWidth: 1200,
        Left: new PanelState(@"C:\Here"), LeftShare: 0.6, RecentFolders: [@"C:\Here"],
        Updates: new UpdateSettings(LastCheckUtc: new DateTime(2026, 6, 1)),
        Startup: new StartupSettings(true, @"C:\Mine", null),
        Favorites: [@"C:\Mine"], Commands: [new CustomCommand("xyz", "Mine", "cmd.exe")]);

    [Fact]
    public void EverythingComesAcrossButThisPCsState()
    {
        var json = SettingsTransfer.Export(There(), new SettingsParts(), Themes);
        Assert.DoesNotContain("RecentFolders", json);
        Assert.DoesNotContain("LastCheckUtc", json);
        Assert.DoesNotContain(@"C:\\There", json);

        var (settings, themes, _, _) = SettingsTransfer.Import(json, Here());
        Assert.Equal("Nord", settings.ColorTheme);
        Assert.True(settings.Display!.ShowHidden);
        Assert.Equal(["Back", "Command:abc"], settings.Display.Toolbar!);
        Assert.False(settings.Operations!.ConfirmDelete);
        Assert.Equal(7, settings.Updates!.EveryDays);
        Assert.Equal(new StartupSettings(false, @"D:\Work", @"E:\Music"), settings.Startup);
        Assert.Equal([@"D:\Work"], settings.Favorites!);
        Assert.Equal("Bash", Assert.Single(settings.Commands!).Name);
        Assert.NotNull(themes);

        // This PC's window, panels, history and update check stay.
        Assert.Equal(500, settings.WindowX);
        Assert.Equal(1200, settings.WindowWidth);
        Assert.False(settings.WindowMaximized);
        Assert.Equal(@"C:\Here", settings.Left!.Path);
        Assert.False(settings.RightActive);
        Assert.Equal(0.6, settings.LeftShare);
        Assert.Equal([@"C:\Here"], settings.RecentFolders!);
        Assert.Equal(new DateTime(2026, 6, 1), settings.Updates.LastCheckUtc);
    }

    // A customized menu gets Pin tab once, after New folder or at the end, unless it's there already.
    [Fact]
    public void ACustomizedMenuGetsPinTabOnce()
    {
        var upgraded = new AppSettings(Display: new DisplaySettings(Menu: ["Rename", "NewFolder", "Properties"])).AddMenuPinTab();
        Assert.Equal(["Rename", "NewFolder", "PinTab", "Properties"], upgraded.Display!.Menu!);
        Assert.True(upgraded.Display.MenuPinTab);
        Assert.Equal(["Rename", "PinTab"], new AppSettings(Display: new DisplaySettings(Menu: ["Rename"])).AddMenuPinTab().Display!.Menu!);
        Assert.Equal(["PinTab", "Rename"], new AppSettings(Display: new DisplaySettings(Menu: ["PinTab", "Rename"])).AddMenuPinTab().Display!.Menu!);
        // Taken out later, it stays out.
        var removed = upgraded with { Display = upgraded.Display with { Menu = ["Rename"] } };
        Assert.Equal(["Rename"], removed.AddMenuPinTab().Display!.Menu!);
        // The standard menu already has it; it's only marked.
        Assert.Null(new AppSettings().AddMenuPinTab().Display!.Menu);
    }

    // Loose items with a ready-made dropdown are folded into it once, where the first of them was; lines keep their look.
    [Fact]
    public void LooseItemsFoldIntoTheirDropdownsOnce()
    {
        const string open = "Split:Open+OpenWith+RunPowerShell+RunAsAdmin+OpenInNewTab+OpenInNewWindow+OpenInOtherPanel";
        var upgraded = new AppSettings(Display: new DisplaySettings(Menu:
            ["Open", "Group[Icons]:PinTab|NewFolder|OpenInNewTab", "Group:ExtractHere|ExtractToOther", "Separator", "OpenWith", "WindowsMenu", "Properties"]))
            .AddMenuReadyDropdowns();
        Assert.Equal([open, "Group[Icons]:PinTab|Split:NewFolder+NewFile+MoveToNewFolder+NewArchive", "Split:ExtractHere+ExtractToOther+MountImage+UnmountImage", "Separator",
            "Split:Properties+WindowsProperties+WindowsMenu"], upgraded.Display!.Menu!);
        Assert.True(upgraded.Display.MenuReadyDropdowns);
        // Taken apart later, it stays apart.
        var undone = upgraded with { Display = upgraded.Display with { Menu = ["Open", "OpenWith"] } };
        Assert.Equal(["Open", "OpenWith"], undone.AddMenuReadyDropdowns().Display!.Menu!);
        // A dropdown of the user's own is left as it is; ones made before get the choices that came later, beside their neighbour.
        Assert.Equal(["Split:OpenWith+RunPowerShell+RunAsAdmin+Open", "Split:Properties+WindowsMenu", "Split:ExtractHere+ExtractToOther+MountImage+UnmountImage"],
            new AppSettings(Display: new DisplaySettings(Menu: ["Split:OpenWith+Open", "Split:Properties+WindowsMenu", "Split:ExtractHere+ExtractToOther"])).AddMenuReadyDropdowns().Display!.Menu!);
        Assert.Null(new AppSettings().AddMenuReadyDropdowns().Display!.Menu);
    }

    // A menu customized before dropdowns gets Copy, Move and Delete as dropdowns once, in lines and out of them.
    // One whose partner is already in the menu stays as it is, and a dropdown taken apart later stays apart.
    [Fact]
    public void ACustomizedMenuGetsTheDropdownsOnce()
    {
        var old = new AppSettings(Display: new DisplaySettings(Menu: ["Group:CopyToOther|Rename|Delete", "MoveToOther", "MoveAs", "Separator"]));
        var upgraded = old.AddMenuDropdowns();
        Assert.Equal(["Group:Split:CopyToOther+CopyAs|Rename|Split:Delete+DeletePermanently", "MoveToOther", "MoveAs", "Separator"], upgraded.Display!.Menu!);
        Assert.True(upgraded.Display.MenuDropdowns);
        var apart = upgraded with { Display = upgraded.Display with { Menu = ["CopyToOther", "CopyAs"] } };
        Assert.Equal(["CopyToOther", "CopyAs"], apart.AddMenuDropdowns().Display!.Menu!);
        Assert.Equal(["Group:Split:CopyToOther+CopyAs|Split:MoveToOther+MoveAs|Rename"],
            new AppSettings(Display: new DisplaySettings(Menu: ["CopyMoveRename"])).AddMenuDropdowns().Display!.Menu!);
        // A partner the menu would drop anyway (sixth in a line) doesn't stop it.
        Assert.Equal(["Split:CopyToOther+CopyAs", "Group:Copy|Cut|Paste|Rename|Properties"],
            new AppSettings(Display: new DisplaySettings(Menu: ["CopyToOther", "Group:Copy|Cut|Paste|Rename|Properties|CopyAs"])).AddMenuDropdowns().Display!.Menu!);
        // The standard menu already has them; it's only marked.
        Assert.Null(new AppSettings().AddMenuDropdowns().Display!.Menu);

        // An export from before dropdowns gets them when it comes in.
        var json = SettingsTransfer.Export(old, new SettingsParts(), Themes);
        var (imported, _, _, _) = SettingsTransfer.Import(json, Here());
        Assert.Equal(upgraded.AddMenuPinTab().AddMenuReadyDropdowns().Display!.Menu, imported.Display!.Menu!);
    }

    [Fact]
    public void PartsLeftOutKeepWhatThisPCHas()
    {
        var json = SettingsTransfer.Export(There(), new SettingsParts(Commands: false, Themes: false, Favorites: false, StartupFolders: false), Themes);
        Assert.DoesNotContain("bash.exe", json);
        Assert.DoesNotContain(@"D:\\Work", json);

        var (settings, themes, _, _) = SettingsTransfer.Import(json, Here());
        Assert.Null(themes);
        Assert.Equal("Mine", Assert.Single(settings.Commands!).Name);
        Assert.Equal([@"C:\Mine"], settings.Favorites!);
        // The choice between remembered and fixed folders still comes across; the folders don't.
        Assert.Equal(new StartupSettings(false, @"C:\Mine", null), settings.Startup);
        Assert.True(settings.Display!.ShowHidden);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{ "App": "SomethingElse", "Version": 1, "Parts": {}, "Settings": {} }""")]
    [InlineData("""{ "App": "SplitPersonality", "Version": 1, "Parts": { "Themes": true }, "Settings": {}, "Themes": [] }""")]
    public void OtherFilesAreRefused(string json) =>
        Assert.Throws<InvalidDataException>(() => SettingsTransfer.Import(json, Here()));

    [Fact]
    public void AFileFromANewerVersionIsRefused()
    {
        var json = SettingsTransfer.Export(There(), new SettingsParts(), Themes).Replace("\"Version\": 1", "\"Version\": 2");
        Assert.Contains("newer version", Assert.Throws<InvalidDataException>(() => SettingsTransfer.Import(json, Here())).Message);
    }
}
