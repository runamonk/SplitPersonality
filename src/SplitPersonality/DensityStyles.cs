using Avalonia;
using Avalonia.Controls;
using Avalonia.Themes.Fluent;

namespace SplitPersonality;

// How much room everything gets, like Firefox's density: rows, list items, buttons and dialog edges.
internal enum Density { Compact, Comfortable, Spacious }

// Swaps the spacing resources the styles use. Comfortable is the look App.axaml starts with.
internal static class DensityStyles
{
    public static void Apply(Density density)
    {
        if (Application.Current is not { } app) return;
        var (dialog, item, itemMargin, action, row, header, tool, menuButton) = density switch
        {
            Density.Compact => (16.0, new Thickness(8, 2), new Thickness(0, 1), new Thickness(10, 4), 22.0, 24.0, 26.0, 48.0),
            Density.Spacious => (32.0, new Thickness(12, 8), new Thickness(0, 3), new Thickness(14, 10), 32.0, 34.0, 36.0, 76.0),
            _ => (26.0, new Thickness(10, 5), new Thickness(0, 2), new Thickness(12, 8), 26.0, 28.0, 30.0, 64.0)
        };
        app.Resources["AppDialogMargin"] = new Thickness(dialog);
        app.Resources["AppItemPadding"] = item;
        app.Resources["AppItemMargin"] = itemMargin;
        app.Resources["AppActionPadding"] = action;
        app.Resources["AppRowHeight"] = row;
        app.Resources["AppHeaderHeight"] = header;
        app.Resources["AppToolSize"] = tool;
        app.Resources["AppMenuButtonWidth"] = menuButton;
        // A line of buttons in the menu is pulled out by its buttons' own padding, so its icons line up with the
        // items' icons and its height matches theirs.
        app.Resources["AppMenuButtonsMargin"] = new Thickness(-item.Left, -item.Top, 0, -item.Top);
        // Fluent's own controls (text boxes, combo boxes, menus) have a compact size too.
        if (app.Styles.OfType<FluentTheme>().FirstOrDefault() is { } fluent)
            fluent.DensityStyle = density == Density.Compact ? DensityStyle.Compact : DensityStyle.Normal;
    }
}
