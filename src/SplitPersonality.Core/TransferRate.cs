namespace SplitPersonality.Core;

// Speed over the last few seconds of a copy, and how long the rest should take at that speed.
public sealed class TransferRate
{
    private const long Window = 3000, Settle = 1000;
    private readonly Queue<(long Tick, long Copied)> _samples = new();

    // Bytes a second, or null until there's a second of copying to go on.
    public double? Add(long tick, long copied)
    {
        _samples.Enqueue((tick, copied));
        while (_samples.Count > 2 && tick - _samples.Peek().Tick > Window) _samples.Dequeue();
        var (first, start) = _samples.Peek();
        if (tick - first < Settle || copied <= start) return null;
        return (copied - start) * 1000.0 / (tick - first);
    }

    // "12.3 MB/s", plus "2 min left" when the total is known.
    public static string Text(double rate, long done, long total)
    {
        var text = SizeText.Short((long)rate) + "/s";
        if (total <= done || rate <= 0) return text;
        var seconds = (int)Math.Ceiling((total - done) / rate);
        var left = seconds < 60 ? $"{seconds} s left"
            : seconds < 3600 ? $"{(seconds + 59) / 60} min left"
            : $"{seconds / 3600} h {seconds % 3600 / 60} min left";
        return text + "  ·  " + left;
    }
}
