namespace SplitPersonality.Core;

public static class SizeText
{
    // Like Explorer: three figures at most, so 1.23 MB, 12.3 MB and 123 MB.
    public static string Short(long bytes)
    {
        if (bytes < 1024) return bytes == 1 ? "1 byte" : $"{bytes} bytes";
        string[] units = ["KB", "MB", "GB", "TB", "PB"];
        double value = bytes;
        var unit = -1;
        do
        {
            value /= 1024;
            unit++;
        } while (value >= 1000 && unit < units.Length - 1);
        return value.ToString(value < 10 ? "0.##" : value < 100 ? "0.#" : "0") + " " + units[unit];
    }

    // Every byte, grouped the computer's way: 1,234,567.
    public static string Exact(long bytes) => bytes.ToString("N0");
}
