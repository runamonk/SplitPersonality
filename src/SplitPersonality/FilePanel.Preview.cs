using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SplitPersonality.Core;

namespace SplitPersonality;

// Resting the mouse on a file shows Windows' thumbnail of it beside the pointer.
public partial class FilePanel
{
    private const int PreviewSize = 256;
    private static readonly TimeSpan PreviewDelay = TimeSpan.FromMilliseconds(500);
    private FileRow? _hovered;
    private DispatcherTimer? _previewTimer;
    // Bumped whenever the preview should go, so a thumbnail still being made is dropped when it's ready.
    private int _previewTurn;

    // over is what the pointer is on; null, or busy (a button held, a wheel turned), puts the preview away.
    private void PreviewHover(object? over, bool busy)
    {
        var row = busy || Host?.Settings.Display?.HoverPreview == false ? null : RowAt(over);
        if (row == _hovered && !busy) return;
        _hovered = row;
        HidePreview();
        if (row is not { IsFolder: false } || Location.Kind is not (LocationKind.Folder or LocationKind.Search) || Devices.IsDevicePath(row.Entry.Path)) return;
        if (_previewTimer == null)
        {
            _previewTimer = new DispatcherTimer { Interval = PreviewDelay };
            _previewTimer.Tick += (_, _) => ShowPreview();
        }
        _previewTimer.Start();
    }

    private async void ShowPreview()
    {
        _previewTimer?.Stop();
        if (_hovered is not { } row) return;
        var turn = ++_previewTurn;
        var path = row.Entry.Path;
        // Videos and big pictures can take a moment; the list keeps moving meanwhile.
        var image = await Task.Run(() => ShellIcons.Thumbnail(path, PreviewSize));
        if (image == null) return;
        if (turn != _previewTurn || _hovered != row)
        {
            image.Dispose();
            return;
        }
        PreviewImage.Source = image;
        Preview.IsOpen = true;
    }

    private void HidePreview()
    {
        _previewTurn++;
        _previewTimer?.Stop();
        Preview.IsOpen = false;
        var old = PreviewImage.Source as Bitmap;
        PreviewImage.Source = null;
        old?.Dispose();
    }
}
