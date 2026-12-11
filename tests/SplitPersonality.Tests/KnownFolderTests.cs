using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using SplitPersonality.Core;
using Location = SplitPersonality.Core.Location;

namespace SplitPersonality.Tests;

public class KnownFolderTests
{
    private static readonly string Desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    private static readonly string Documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    [Fact]
    public void ShellNamesAreTheRealFolders()
    {
        Assert.Equal(Desktop, KnownFolders.Resolve("shell:Desktop"));
        Assert.Equal(Desktop, KnownFolders.Resolve("SHELL:desktop"));
        Assert.Equal(Documents, KnownFolders.Resolve("shell:Personal"));
        Assert.Equal(Path.Combine(Documents, "Notes", "2026"), KnownFolders.Resolve(@"shell:Documents\Notes\2026"));
        Assert.True(Directory.Exists(KnownFolders.Resolve("shell:Downloads")));
    }

    [Theory]
    [InlineData(@"C:\Temp")]
    [InlineData("shell:NoSuchFolder")]
    [InlineData("shell:AAAAABBBBCCCCDDDD==")]
    public void AnythingElseIsLeftAlone(string path) => Assert.Equal(path, KnownFolders.Resolve(path));

    [Fact]
    public void TheyAreFoldersNotDevices()
    {
        Assert.False(Devices.IsDevicePath("shell:Downloads"));
        Assert.True(Devices.IsDevicePath("shell:AAAAABBBBCCCCDDDD=="));
        Assert.Equal(new Location(LocationKind.Folder, Desktop), Location.Parse("shell:Desktop"));
        Assert.Equal(Desktop, PathRules.Normalize("shell:Desktop"));
    }

    [Fact]
    public void FavoritesStartWithTheUsualFolders()
    {
        var fresh = new AppSettings();
        Assert.Equal(AppSettings.DefaultFavorites, fresh.FavoriteList);
        Assert.True(fresh.IsFavorite(Desktop));

        // Taking one away keeps the others, still by their shell: names.
        var fewer = fresh.ToggleFavorite(Desktop);
        Assert.Equal(["shell:Downloads"], fewer.Favorites!);
        Assert.False(fewer.IsFavorite(Desktop));

        // Emptied on purpose, they stay empty.
        Assert.Empty(new AppSettings(Favorites: []).FavoriteList);
    }

    [AvaloniaFact]
    public void TheAddButtonsArrowOffersWindowsFolders()
    {
        var dialog = new FavoritesDialog(["shell:Downloads"]);
        dialog.FillKnownMenu();
        var items = dialog.KnownMenu.Items.OfType<MenuItem>().ToDictionary(i => (string)i.Header!);
        Assert.Equal("Desktop", items.Keys.First());
        Assert.False(items["Downloads"].IsEnabled);
        Assert.True(items["Desktop"].IsEnabled);

        items["Desktop"].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(["shell:Downloads", "shell:Desktop"], dialog.Paths);

        // The same folder by its real path isn't added twice.
        dialog.Add(Desktop);
        Assert.Equal(2, dialog.Paths.Length);
    }

    [AvaloniaFact]
    public void TheArrowsMenuIsNotEmptyWhenItOpens()
    {
        var dialog = new FavoritesDialog([]);
        dialog.Show();
        dialog.KnownMenu.ShowAt(dialog.AddButton);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var popup = (Avalonia.Controls.Primitives.Popup)typeof(Avalonia.Controls.Primitives.PopupFlyoutBase).GetProperty("Popup",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)!.GetValue(dialog.KnownMenu)!;
        var presenter = (MenuFlyoutPresenter)popup.Child!;
        Assert.True(popup.IsOpen);
        Assert.Contains("Desktop", Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(presenter).OfType<MenuItem>().Select(i => (string)i.Header!));
        dialog.Close();
    }

    [Fact]
    public void ASavedListGetsTheDefaultsOnce()
    {
        var mine = new AppSettings(Favorites: [@"C:\Mine", Desktop]).AddDefaultFavorites();
        // Desktop is there by its real path already, so only Downloads goes in front.
        Assert.Equal(["shell:Downloads", @"C:\Mine", Desktop], mine.Favorites!);
        Assert.True(mine.DefaultFavoritesAdded);

        // Taken out afterwards, it stays out.
        var fewer = mine with { Favorites = [@"C:\Mine"] };
        Assert.Equal([@"C:\Mine"], fewer.AddDefaultFavorites().Favorites!);

        // A fresh start just uses the defaults.
        Assert.Equal(AppSettings.DefaultFavorites, new AppSettings().AddDefaultFavorites().FavoriteList);
    }
}
