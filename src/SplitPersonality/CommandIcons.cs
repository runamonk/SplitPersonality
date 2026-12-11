using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace SplitPersonality;

// Icons for custom commands. An exe or dll the user points at stays where it is; a picture or .ico is copied in
// next to the settings, named only by its file name in IconFile, so an export can carry it to another PC.
internal static class CommandIcons
{
    public static string Folder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SplitPersonality", "icons");

    public static readonly string[] Pictures = [".png", ".jpg", ".jpeg", ".bmp", ".gif"];
    public static readonly string[] Resources = [".exe", ".dll", ".ico", ".icl", ".cpl"];

    public static bool IsPicture(string file) => Pictures.Contains(Path.GetExtension(file).ToLowerInvariant());

    // Pictures and .ico files are copied in; an exe or dll is pointed at, with the icon's number.
    public static bool IsCopyable(string file) => IsPicture(file) || Path.GetExtension(file).Equals(".ico", StringComparison.OrdinalIgnoreCase);

    // A copied picture is a bare file name; anything else is a full path.
    public static bool IsCopy(string iconFile) => Path.GetFileName(iconFile) == iconFile;

    public static string PathOf(string iconFile) => IsCopy(iconFile) ? Path.Combine(Folder, iconFile) : iconFile;

    // Copies a picture or .ico in and returns its IconFile. Each pick gets its own name, so a cached old picture never shows.
    public static string Copy(string picture)
    {
        Directory.CreateDirectory(Folder);
        var name = Guid.NewGuid().ToString("N")[..12] + Path.GetExtension(picture).ToLowerInvariant();
        File.Copy(picture, Path.Combine(Folder, name));
        return name;
    }

    // The command's icon: its own, or the program's when it has none or its own can't be read.
    public static Bitmap? Get(CustomCommand command, int size = 16)
    {
        if (command.IconFile is { } iconFile && Load(PathOf(iconFile), command.IconIndex, size) is { } icon) return icon;
        return CustomCommands.Program(command.Command) is { } program ? ShellIcons.Get(program, size) : null;
    }

    // The icon as shown in menus and on the toolbar. A theme with line icons tints it in its icon colour:
    // the program's shape stays, its own colours go. The light parts carry the colour on a dark theme, the dark parts on a light one.
    public static Control? View(CustomCommand command, int size = 16)
    {
        if (Get(command, size) is not { } icon) return null;
        if (!AppThemes.LineIcons || Mask(icon, AppThemes.Dark) is not { } mask) return new Image { Source = icon, Width = size, Height = size };
        var shape = new Avalonia.Controls.Shapes.Rectangle { Width = size, Height = size, OpacityMask = new ImageBrush(mask) { Stretch = Stretch.Uniform } };
        shape.Bind(Avalonia.Controls.Shapes.Shape.FillProperty, new DynamicResourceExtension("AppIconBrush"));
        return shape;
    }

    private static readonly ConditionalWeakTable<Bitmap, Bitmap> DarkMasks = new(), LightMasks = new();

    // How much each pixel shows, from its brightness. Null for a pixel layout it doesn't know.
    internal static Bitmap? Mask(Bitmap icon, bool dark)
    {
        var masks = dark ? DarkMasks : LightMasks;
        if (masks.TryGetValue(icon, out var known)) return known;
        var bgr = icon.Format == PixelFormat.Bgra8888;
        if (!bgr && icon.Format != PixelFormat.Rgba8888) return null;
        var premultiplied = icon.AlphaFormat != AlphaFormat.Unpremul;
        var (width, height) = (icon.PixelSize.Width, icon.PixelSize.Height);
        var stride = width * 4;
        var pixels = new byte[stride * height];
        var buffer = Marshal.AllocHGlobal(pixels.Length);
        try
        {
            icon.CopyPixels(new PixelRect(icon.PixelSize), buffer, pixels.Length, stride);
            Marshal.Copy(buffer, pixels, 0, pixels.Length);
        }
        finally { Marshal.FreeHGlobal(buffer); }
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var a = pixels[i + 3];
            if (a == 0) { pixels[i] = pixels[i + 1] = pixels[i + 2] = 0; continue; }
            double r = pixels[i + (bgr ? 2 : 0)], g = pixels[i + 1], b = pixels[i + (bgr ? 0 : 2)];
            if (premultiplied) { r = r * 255 / a; g = g * 255 / a; b = b * 255 / a; }
            var light = Math.Clamp((0.299 * r + 0.587 * g + 0.114 * b) / 255, 0, 1);
            var shown = (byte)(a * (0.35 + 0.65 * (dark ? light : 1 - light)));
            pixels[i] = pixels[i + 1] = pixels[i + 2] = pixels[i + 3] = shown; // white, premultiplied
        }
        var mask = new WriteableBitmap(icon.PixelSize, icon.Dpi, PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var frame = mask.Lock())
            for (var y = 0; y < height; y++) Marshal.Copy(pixels, y * stride, frame.Address + y * frame.RowBytes, stride);
        masks.AddOrUpdate(icon, mask);
        return mask;
    }

    public static Bitmap? Load(string file, int index, int size)
    {
        if (!File.Exists(file)) return null;
        if (!IsPicture(file)) return ShellIcons.FromResource(file, index, size);
        var key = $"{file}|{size}";
        lock (PictureCache)
            if (PictureCache.TryGetValue(key, out var cached)) return cached;
        Bitmap? picture = null;
        try
        {
            using var full = new Bitmap(file);
            var scale = Math.Min((double)size / full.PixelSize.Width, (double)size / full.PixelSize.Height);
            picture = scale >= 1 ? new Bitmap(file)
                : full.CreateScaledBitmap(new PixelSize(Math.Max(1, (int)(full.PixelSize.Width * scale)), Math.Max(1, (int)(full.PixelSize.Height * scale))));
        }
        catch (Exception) { } // a damaged or odd picture just shows the program's icon
        lock (PictureCache) PictureCache[key] = picture;
        return picture;
    }

    private static readonly Dictionary<string, Bitmap?> PictureCache = new(StringComparer.OrdinalIgnoreCase);

    // Removes copied pictures no command uses any more, such as one replaced or one from a cancelled Settings.
    public static void Clean(IEnumerable<CustomCommand>? commands)
    {
        if (!Directory.Exists(Folder)) return;
        var used = (commands ?? []).Select(c => c.IconFile).OfType<string>().Where(IsCopy).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(Folder))
        {
            if (used.Contains(Path.GetFileName(file))) continue;
            try { File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    // The copied pictures these commands use, as name and base64, for an export.
    public static Dictionary<string, string>? Embed(IEnumerable<CustomCommand>? commands)
    {
        var icons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in (commands ?? []).Select(c => c.IconFile).OfType<string>().Where(IsCopy))
        {
            var file = Path.Combine(Folder, name);
            if (!icons.ContainsKey(name) && File.Exists(file)) icons[name] = Convert.ToBase64String(File.ReadAllBytes(file));
        }
        return icons.Count > 0 ? icons : null;
    }

    // Writes an import's pictures. Only plain picture file names are taken, so a file can't write anywhere else.
    public static void Unpack(IReadOnlyDictionary<string, string>? icons)
    {
        if (icons == null) return;
        foreach (var (name, data) in icons)
        {
            if (!IsCopy(name) || !IsCopyable(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;
            byte[] bytes;
            try { bytes = Convert.FromBase64String(data); }
            catch (FormatException) { continue; }
            // One that can't be written shows the program's icon instead.
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllBytes(Path.Combine(Folder, name), bytes);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
