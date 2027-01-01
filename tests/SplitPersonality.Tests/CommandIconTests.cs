using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;

namespace SplitPersonality.Tests;

public class CommandIconTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sp-icons-" + Guid.NewGuid().ToString("N"));
    private readonly string _was = CommandIcons.Folder;

    public CommandIconTests()
    {
        Directory.CreateDirectory(_root);
        CommandIcons.Folder = Path.Combine(_root, "icons");
    }

    public void Dispose()
    {
        CommandIcons.Folder = _was;
        Directory.Delete(_root, true);
    }

    // With line icons, a command's icon is tinted: shown through a mask in the theme's icon colour, the light parts
    // strongest on a dark theme and the dark parts on a light one. Without, it's the program's own.
    [AvaloniaFact]
    public void CommandIconsAreTintedWhenTheThemeUsesLineIcons()
    {
        var was = AppThemes.All.Single(t => t.Name == "Dark");
        try
        {
            var command = new CustomCommand("c", "cmd", "\"C:\\Windows\\System32\\cmd.exe\" {folder}");
            AppThemes.Apply(was with { LineIcons = false });
            Assert.IsType<Avalonia.Controls.Image>(CommandIcons.View(command));
            AppThemes.Apply(was with { LineIcons = true });
            var tinted = Assert.IsType<Avalonia.Controls.Shapes.Rectangle>(CommandIcons.View(command));
            Assert.IsType<Avalonia.Media.ImageBrush>(tinted.OpacityMask);

            // One white pixel and one black, both solid.
            var icon = new Avalonia.Media.Imaging.WriteableBitmap(new Avalonia.PixelSize(2, 1), new Avalonia.Vector(96, 96),
                Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul);
            using (var frame = icon.Lock())
                System.Runtime.InteropServices.Marshal.Copy(new byte[] { 255, 255, 255, 255, 0, 0, 0, 255 }, 0, frame.Address, 8);
            byte[] Alphas(bool dark)
            {
                var mask = CommandIcons.Mask(icon, dark)!;
                var buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(8);
                try
                {
                    mask.CopyPixels(new Avalonia.PixelRect(0, 0, 2, 1), buffer, 8, 8);
                    return [System.Runtime.InteropServices.Marshal.ReadByte(buffer, 3), System.Runtime.InteropServices.Marshal.ReadByte(buffer, 7)];
                }
                finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer); }
            }
            Assert.Equal(new byte[] { 255, 89 }, Alphas(dark: true));
            Assert.Equal(new byte[] { 89, 255 }, Alphas(dark: false));
        }
        finally { AppThemes.Apply(was); }
    }

    private string Picture(string name, byte fill)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllBytes(path, [fill, fill, fill]);
        return path;
    }

    [AvaloniaFact]
    public void ShellIconsAreCachedPerSize()
    {
        if (!OperatingSystem.IsWindows()) return;
        var path = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var small = ShellIcons.Get(path, 16);
        Assert.NotNull(small);
        Assert.Equal(16, small.PixelSize.Width);
        Assert.Equal(48, ShellIcons.Get(path, 48)!.PixelSize.Width);
        Assert.Same(small, ShellIcons.Get(path, 16));
    }

    // A real picture used to come back as its own thumbnail, which then stood for every file of its type.
    [AvaloniaFact]
    public void PicturesGetTheirTypesIconNotAThumbnail()
    {
        var shell32 = Path.Combine(Environment.SystemDirectory, "shell32.dll");
        var real = Path.Combine(_root, "real.png");
        ShellIcons.FromResource(shell32, 3, 64)!.Save(real, PngBitmapEncoderOptions.Default);
        var fake = Picture("fake.png", 7);
        static byte[] Pixels(Avalonia.Media.Imaging.Bitmap bitmap)
        {
            var size = bitmap.PixelSize;
            var pixels = new byte[size.Width * size.Height * 4];
            var handle = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
            try { bitmap.CopyPixels(new Avalonia.PixelRect(size), handle.AddrOfPinnedObject(), pixels.Length, size.Width * 4); }
            finally { handle.Free(); }
            return pixels;
        }
        Assert.Equal(Pixels(ShellIcons.Get(fake, 32)!), Pixels(ShellIcons.Get(real, 32)!));
    }

    [Fact]
    public void PicturesAndIcoFilesAreCopiedButProgramsArePointedAt()
    {
        Assert.True(CommandIcons.IsCopyable(@"C:\a\b.png"));
        Assert.True(CommandIcons.IsCopyable(@"C:\a\b.ICO"));
        Assert.False(CommandIcons.IsCopyable(@"C:\a\b.exe"));
        Assert.False(CommandIcons.IsCopyable(@"C:\a\b.dll"));

        var name = CommandIcons.Copy(Picture("logo.png", 1));
        Assert.True(CommandIcons.IsCopy(name));
        Assert.EndsWith(".png", name);
        Assert.Equal(Path.Combine(CommandIcons.Folder, name), CommandIcons.PathOf(name));
        Assert.Equal(@"C:\Windows\System32\shell32.dll", CommandIcons.PathOf(@"C:\Windows\System32\shell32.dll"));

        // A second pick of the same picture gets its own name.
        Assert.NotEqual(name, CommandIcons.Copy(Picture("logo.png", 2)));
    }

    [Fact]
    public void PicturesNoCommandUsesAreCleanedUp()
    {
        var kept = CommandIcons.Copy(Picture("a.png", 1));
        var dropped = CommandIcons.Copy(Picture("b.png", 2));
        CommandIcons.Clean([new CustomCommand("1", "One", "cmd.exe", IconFile: kept)]);
        Assert.True(File.Exists(CommandIcons.PathOf(kept)));
        Assert.False(File.Exists(CommandIcons.PathOf(dropped)));
    }

    [Fact]
    public void AnExportCarriesThePicturesToAnotherPC()
    {
        var name = CommandIcons.Copy(Picture("a.png", 7));
        AppSettings settings = new(Commands:
        [
            new CustomCommand("1", "One", "cmd.exe", IconFile: name),
            new CustomCommand("2", "Two", "cmd.exe", IconFile: @"C:\Windows\System32\shell32.dll", IconIndex: 4)
        ]);
        var json = SettingsTransfer.Export(settings, new SettingsParts(Themes: false), "[]");
        File.Delete(CommandIcons.PathOf(name));

        var (imported, _, _, icons) = SettingsTransfer.Import(json, new AppSettings());
        Assert.Equal(name, Assert.Single(icons!).Key);
        CommandIcons.Unpack(icons);
        Assert.Equal([7, 7, 7], File.ReadAllBytes(CommandIcons.PathOf(name)));
        Assert.Equal(4, imported.Commands![1].IconIndex);

        // Without the commands, no pictures.
        Assert.DoesNotContain("\"Icons\"", SettingsTransfer.Export(settings, new SettingsParts(Commands: false, Themes: false), "[]"));
    }

    [Fact]
    public void AnImportCannotWriteOutsideTheIconsFolder()
    {
        var data = Convert.ToBase64String([1]);
        CommandIcons.Unpack(new Dictionary<string, string>
        {
            [@"..\evil.png"] = data, [@"C:\evil.png"] = data, ["run.exe"] = data, ["bad.png"] = "not base64!", ["fine.png"] = data
        });
        Assert.Equal(["fine.png"], Directory.GetFiles(CommandIcons.Folder).Select(Path.GetFileName));
        Assert.False(File.Exists(Path.Combine(_root, "evil.png")));
    }

    [AvaloniaFact]
    public void IconsComeOutOfProgramsByNumber()
    {
        var shell32 = Path.Combine(Environment.SystemDirectory, "shell32.dll");
        Assert.True(ShellIcons.CountResources(shell32) > 10);
        Assert.Equal(32, ShellIcons.FromResource(shell32, 3, 32)!.PixelSize.Width);
        Assert.Equal(0, ShellIcons.CountResources(Picture("not-a-program.exe", 0)));

        // A picture is scaled down to fit.
        var png = Path.Combine(_root, "big.png");
        ShellIcons.FromResource(shell32, 3, 64)!.Save(png, PngBitmapEncoderOptions.Default);
        Assert.Equal(16, CommandIcons.Load(png, 0, 16)!.PixelSize.Width);

        // A command whose icon is gone falls back to its program's.
        var command = new CustomCommand("1", "One", "cmd.exe", IconFile: "missing.png");
        Assert.NotNull(CommandIcons.Get(command));
        Assert.NotNull(CommandIcons.Get(command with { IconFile = shell32, IconIndex = 3 }));
    }
}
