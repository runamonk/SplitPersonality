using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using SplitPersonality.Core;

namespace SplitPersonality;

// Properties for a whole drive: what it is, what it's on, how full it is, and its label.
public partial class MainWindow
{
    internal static bool IsDriveRoot(string path) => path.Length == 3 && path[1] == ':' && path[2] == '\\';

    // Can be ejected: a disc, a card, a USB stick or disk.
    private static bool Ejectable(string drive, DriveType kind) =>
        kind is DriveType.Removable or DriveType.CDRom || kind == DriveType.Fixed && DriveEject.IsHotplug(drive);

    // True when the label was changed.
    internal async Task<bool> ShowDrivePropertiesDialog(string root)
    {
        var letter = root[..2].ToUpperInvariant();
        var drive = new DriveInfo(root);
        var kind = drive.DriveType;
        var ready = drive.IsReady;
        var label = ready ? drive.VolumeLabel : "";
        var (model, bus) = await Task.Run(() => DriveEject.Device(root));
        var mounted = kind == DriveType.CDRom && DiscMounts.IsMountedImage(root);
        var hotplug = kind == DriveType.Fixed && DriveEject.IsHotplug(root);
        var what = mounted ? "Mounted disc image"
            : kind switch
            {
                DriveType.Fixed => hotplug ? "External disk" : "Local disk",
                DriveType.Removable => bus == "USB" ? "USB drive" : "Removable drive",
                DriveType.CDRom => ready ? "Disc drive" : "Disc drive, empty",
                DriveType.Network => "Network drive",
                DriveType.Ram => "RAM disk",
                _ => "Drive"
            };
        if (!ready && kind != DriveType.CDRom) what += ", not ready";

        var name = (label.Length > 0 ? label : what) + $" ({letter})";
        var dialog = Dialog(name + " properties");
        dialog.Width = 500;

        var rows = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowSpacing = 8, ColumnSpacing = 12 };
        void Row(string text, Control value)
        {
            var row = rows.RowDefinitions.Count;
            rows.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var title = new TextBlock { Text = text, Opacity = 0.65, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(title, row);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);
            rows.Children.Add(title);
            rows.Children.Add(value);
        }
        static SelectableTextBlock Plain(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };

        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        if (ShellIcons.Get(root, 48) is { } icon) header.Children.Add(new Image { Source = icon, Width = 48, Height = 48 });
        header.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children =
        {
            new TextBlock { Text = name, FontSize = 20, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 380 },
            // Without a label the title says it already.
            new TextBlock { Text = what, Opacity = 0.65, IsVisible = label.Length > 0 }
        }});

        // Only a drive that's there can have its label changed.
        TextBox? labelBox = null;
        if (ready && kind != DriveType.CDRom && kind != DriveType.Network)
        {
            labelBox = new TextBox { Text = label, PlaceholderText = "No label" };
            Row("Label", labelBox);
        }
        if (model != null || bus != null) Row("Device", Plain(string.Join(" · ", new[] { model, bus }.OfType<string>())));
        if (ready)
        {
            Row("File system", Plain(drive.DriveFormat));
            long total = drive.TotalSize, free = drive.AvailableFreeSpace, used = total - drive.TotalFreeSpace;
            static string Bytes(long bytes) => $"{SizeText.Short(bytes)} ({SizeText.Exact(bytes)} bytes)";
            Row("Used", Plain(Bytes(used)));
            Row("Free", Plain(Bytes(free)));
            Row("Capacity", Plain(Bytes(total)));
            // Red when nearly full, as in the drives list.
            var share = total > 0 ? (double)used / total : 0;
            var bar = new ProgressBar { Minimum = 0, Maximum = 1, Value = share, Height = 8, MinHeight = 8 };
            if (share >= 0.9) bar.Foreground = Brushes.IndianRed;
            Row("", new StackPanel { Spacing = 4, Children = { bar, new TextBlock { Text = $"{share:P0} full", Opacity = 0.65, FontSize = 11 } } });
        }

        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        error.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("AppErrorBrush"));
        var body = new StackPanel { Spacing = 14, Children = { header, rows, error } };

        var windows = new Button { Content = "Windows properties…", Classes = { "action", "quiet" } };
        windows.Click += (_, _) => ShowWindowsProperties(root);
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { windows } };
        var eject = false;
        if (Ejectable(root, kind))
        {
            var button = new Button { Content = mounted ? "Unmount" : "Eject", Classes = { "action", "quiet" } };
            button.Click += (_, _) => { eject = true; dialog.Close(false); };
            left.Children.Add(button);
        }
        var ok = new Button { Content = "OK", Classes = { "action", "primary" } };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Classes = { "action", "quiet" } };
        cancel.Click += (_, _) => dialog.Close(false);
        ok.Click += (_, _) =>
        {
            var wanted = (labelBox?.Text ?? label).Trim();
            if (labelBox == null || wanted == label) { dialog.Close(false); return; }
            try
            {
                drive.VolumeLabel = wanted;
                dialog.Close(true);
            }
            catch (UnauthorizedAccessException)
            {
                error.Text = $"Windows only lets an administrator rename {letter}. Run Split Personality as administrator to change it.";
                error.IsVisible = true;
            }
            catch (IOException e)
            {
                error.Text = $"Couldn't rename {letter}: {e.Message}";
                error.IsVisible = true;
            }
        };

        var buttons = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { cancel, ok } };
        Grid.SetColumn(right, 2);
        buttons.Children.Add(left);
        buttons.Children.Add(right);
        body.Children.Add(buttons);

        dialog.Content = new Border { [!MarginProperty] = new DynamicResourceExtension("AppDialogMargin"), Child = body };
        dialog.Opened += (_, _) => ok.Focus();
        var renamed = await ShowOwnedDialogAsync<bool>(dialog);
        if (eject) await EjectDrive(root);
        // The drive list shows labels.
        if (renamed)
            foreach (var panel in new[] { LeftPanel, RightPanel })
                if (panel.Location.Kind == LocationKind.Computer) await panel.Refresh();
        return renamed;
    }
}
