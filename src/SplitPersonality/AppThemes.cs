using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace SplitPersonality;

// Swatch is the menu circle's color; without one the menu shows Accent.
// Code is kept so theme files copy across from Brain Pending; this app has no code blocks.
// Tooltip is the tooltip background; without one it is Surface moved a little further toward Text.
// AccentText, Notice, NoticeText and Error fall back to fixed light or dark colors.
// LineIcons: files and folders drawn as outlines; false shows Windows' own icons. Null is on.
// FileIcon is those outlines' color; without one it is Icon.
internal sealed record AppColorTheme(string Name, bool Dark, string Surface, string Text, string Accent, string Selection, string Icon, string Line, string Link,
    string? Swatch = null, string? Code = null, string? Tooltip = null, string? AccentText = null, string? Notice = null, string? NoticeText = null, string? Error = null,
    int? CornerRadius = null, bool? LineIcons = null, string? FileIcon = null,
    string? CodeKeyword = null, string? CodeString = null, string? CodeNumber = null, string? CodeComment = null)
{
    // Null and 0 are both square. Brain Pending reads the same file and ignores this one.
    public const int MaxCornerRadius = 20;
    [JsonIgnore] public bool LineIconsOrDefault => LineIcons ?? true;
    [JsonIgnore] public string FileIconOrDefault => FileIcon ?? Icon;
    [JsonIgnore] public string CodeOrDefault => Code ?? AppThemes.Mix(Surface, Text, 0.08);
    [JsonIgnore] public string TooltipOrDefault => Tooltip ?? AppThemes.Mix(Surface, Text, 0.12);
    [JsonIgnore] public string AccentTextOrDefault => AccentText ?? (Dark ? Surface : "#FFFFFF");
    [JsonIgnore] public string NoticeOrDefault => Notice ?? (Dark ? Selection : "#FFF0CA");
    [JsonIgnore] public string NoticeTextOrDefault => NoticeText ?? (Dark ? Text : "#594718");
    [JsonIgnore] public string ErrorOrDefault => Error ?? (Dark ? "#FF7777" : "#B42318");

    // Older theme files have no syntax colors. Use the matching palette or the light/dark defaults.
    private AppColorTheme CodeTheme => AppThemes.All.FirstOrDefault(t => t.Name == Name && t.Dark == Dark)
        ?? AppThemes.All.First(t => t.Name == (Dark ? "Dark" : "Light"));
    [JsonIgnore] public string KeywordColor => CodeKeyword ?? CodeTheme.CodeKeyword!;
    [JsonIgnore] public string StringColor => CodeString ?? CodeTheme.CodeString!;
    [JsonIgnore] public string NumberColor => CodeNumber ?? CodeTheme.CodeNumber!;
    [JsonIgnore] public string CommentColor => CodeComment ?? CodeTheme.CodeComment!;
}

internal static class AppThemes
{
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref uint value, int size);

    public static void ApplyTitleBar(Window window, AppColorTheme theme)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        var handle = window.TryGetPlatformHandle();
        if (handle is not { HandleDescriptor: "HWND" } || handle.Handle == IntPtr.Zero) return;

        var surface = Color.Parse(theme.Surface);
        var text = Color.Parse(theme.Text);
        // Windows COLORREF stores red in the lowest byte.
        uint captionColor = (uint)(surface.R | surface.G << 8 | surface.B << 16);
        uint textColor = (uint)(text.R | text.G << 8 | text.B << 16);
        DwmSetWindowAttribute(handle.Handle, DwmwaCaptionColor, ref captionColor, sizeof(uint));
        DwmSetWindowAttribute(handle.Handle, DwmwaTextColor, ref textColor, sizeof(uint));
    }

    public static readonly AppColorTheme[] All = LoadDefaults();

    // Moves color `from` toward `to` by `amount` (0-1).
    public static string Mix(string from, string to, double amount)
    {
        var a = Color.Parse(from);
        var b = Color.Parse(to);
        byte Lerp(byte x, byte y) => (byte)Math.Round(x + (y - x) * amount);
        return $"#{Lerp(a.R, b.R):X2}{Lerp(a.G, b.G):X2}{Lerp(a.B, b.B):X2}";
    }

    private static AppColorTheme[] LoadDefaults()
    {
        using var stream = typeof(AppThemes).Assembly.GetManifestResourceStream("SplitPersonality.DefaultThemes.json")!;
        return System.Text.Json.JsonSerializer.Deserialize<AppColorTheme[]>(stream)!;
    }

    public static AppColorTheme Resolve(AppSettings settings, bool? systemDark = null)
    {
        var dark = settings.DarkTheme ?? systemDark
            ?? (Application.Current?.PlatformSettings?.GetColorValues().ThemeVariant == Avalonia.Platform.PlatformThemeVariant.Dark);
        return All.FirstOrDefault(t => t.Name == settings.ColorTheme)
            ?? All.Single(t => t.Name == (dark ? "Dark" : "Light"));
    }

    // Fluent's own controls read these two, and everything of ours points at ControlCornerRadius,
    // so the theme's one number rounds (or squares) the lot. Set on the app, it wins over Fluent's values.
    private static void ApplyCorners(int radius)
    {
        if (Application.Current is not { } app) return;
        var corners = new CornerRadius(Math.Clamp(radius, 0, AppColorTheme.MaxCornerRadius));
        app.Resources["ControlCornerRadius"] = corners;
        app.Resources["OverlayCornerRadius"] = corners;
    }

    // The theme in use draws line icons. The file rows read it as they're made.
    public static bool LineIcons { get; private set; } = true;

    // Whether the theme in use is a dark one; command icons are tinted the other way round on a light one.
    public static bool Dark { get; private set; } = true;

    public static void Apply(AppColorTheme theme)
    {
        LineIcons = theme.LineIconsOrDefault;
        Dark = theme.Dark;
        if (Application.Current is not { } app) return;
        ApplyCorners(theme.CornerRadius ?? 0);
        var variant = theme.Dark ? ThemeVariant.Dark : ThemeVariant.Light;
        var surface = Color.Parse(theme.Surface);
        var text = Color.Parse(theme.Text);
        var selection = Color.Parse(theme.Selection);
        var accent = Color.Parse(theme.Accent);
        var palette = app.Styles.OfType<FluentTheme>().FirstOrDefault();
        if (palette != null)
        {
            palette.Palettes[variant] = new ColorPaletteResources
            {
                Accent = accent, RegionColor = surface,
                AltHigh = surface, AltMedium = surface, AltLow = surface, AltMediumHigh = surface, AltMediumLow = surface,
                BaseHigh = text, BaseMediumHigh = text, BaseMedium = text, BaseMediumLow = selection, BaseLow = selection,
                ChromeHigh = selection, ChromeMedium = selection, ChromeMediumLow = surface, ChromeLow = surface,
                ChromeAltLow = selection, ChromeBlackHigh = surface, ChromeWhite = text,
                ChromeDisabledHigh = selection, ChromeDisabledLow = selection
            };
        }
        void Brush(string key, string color) => app.Resources[key] = new SolidColorBrush(Color.Parse(color));
        Brush("AppLineBrush", theme.Line);
        // Override the shared brushes too: controls and the editor consume these
        // directly, and replacing a Fluent palette alone leaves cached brushes.
        foreach (var key in new[] { "SystemControlForegroundBaseLowBrush", "SystemControlForegroundBaseMediumLowBrush",
            "SystemControlBackgroundBaseLowBrush", "SystemControlBackgroundChromeHighBrush",
            "SystemControlBackgroundChromeMediumBrush", "SystemControlBackgroundChromeDisabledHighBrush" })
            Brush(key, theme.Line);
        foreach (var key in new[] { "SystemControlForegroundBaseHighBrush", "SystemControlForegroundBaseMediumBrush",
            "SystemControlForegroundBaseMediumHighBrush" }) Brush(key, theme.Text);
        foreach (var key in new[] { "SystemControlBackgroundAltHighBrush", "SystemControlBackgroundChromeMediumLowBrush",
            "SystemControlBackgroundChromeLowBrush" }) Brush(key, theme.Surface);
        Brush("AppSurfaceBrush", theme.Surface);
        Brush("AppTextBrush", theme.Text);
        Brush("AppAccentBrush", theme.Accent);
        Brush("AppAccentTextBrush", theme.AccentTextOrDefault);
        Brush("AppIconBrush", theme.Icon);
        Brush("AppFileIconBrush", theme.FileIconOrDefault);
        Brush("AppLinkBrush", theme.Link);
        Brush("AppCodeKeywordBrush", theme.KeywordColor);
        Brush("AppCodeStringBrush", theme.StringColor);
        Brush("AppCodeNumberBrush", theme.NumberColor);
        Brush("AppCodeCommentBrush", theme.CommentColor);
        Brush("AppCodeBrush", theme.CodeOrDefault);
        Brush("AppTooltipBrush", theme.TooltipOrDefault);
        Brush("AppSelectionBrush", theme.Selection);
        Brush("AppNoticeBrush", theme.NoticeOrDefault);
        Brush("AppNoticeTextBrush", theme.NoticeTextOrDefault);
        Brush("AppErrorBrush", theme.ErrorOrDefault);
        app.RequestedThemeVariant = variant;
    }
}
