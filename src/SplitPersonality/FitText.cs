using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace SplitPersonality;

// A TextBlock that shows Long when it fits and Short when it doesn't, such as a drive's free space in a narrow Size column.
internal sealed class FitText : TextBlock
{
    public static readonly StyledProperty<string?> LongProperty = AvaloniaProperty.Register<FitText, string?>(nameof(Long));
    public static readonly StyledProperty<string?> ShortProperty = AvaloniaProperty.Register<FitText, string?>(nameof(Short));

    static FitText() => AffectsMeasure<FitText>(LongProperty, ShortProperty);

    public string? Long { get => GetValue(LongProperty); set => SetValue(LongProperty, value); }
    public string? Short { get => GetValue(ShortProperty); set => SetValue(ShortProperty, value); }

    protected override Type StyleKeyOverride => typeof(TextBlock);

    protected override Size MeasureOverride(Size availableSize)
    {
        var text = Long;
        if (!string.IsNullOrEmpty(Short) && Short != Long && !double.IsInfinity(availableSize.Width))
        {
            using var layout = new TextLayout(Long, new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), FontSize, Foreground);
            if (layout.WidthIncludingTrailingWhitespace + Padding.Left + Padding.Right > availableSize.Width) text = Short;
        }
        // Only set when it changes, so the next measure finds nothing to do.
        if (Text != text) SetCurrentValue(TextProperty, text);
        return base.MeasureOverride(availableSize);
    }
}
