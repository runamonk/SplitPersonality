using SplitPersonality.Core;

namespace SplitPersonality.Tests;

public sealed class FolderSizeTests
{
    [Fact]
    public void EverythingUnderTheFolderCounts()
    {
        var root = Path.Combine(Path.GetTempPath(), "SplitPersonality-size-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "a", "b"));
            File.WriteAllText(Path.Combine(root, "one.txt"), "123");
            File.WriteAllText(Path.Combine(root, "a", "b", "two.txt"), "45678");
            var hidden = Path.Combine(root, "a", "hidden.txt");
            File.WriteAllText(hidden, "9");
            File.SetAttributes(hidden, FileAttributes.Hidden);
            Assert.Equal(9, FolderSize.Measure(root));
            Assert.Null(FolderSize.Measure(root, new CancellationToken(true)));
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(root, recursive: true);
        }
    }
}
