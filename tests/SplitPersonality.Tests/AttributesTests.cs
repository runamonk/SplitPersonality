using SplitPersonality.Core;

namespace SplitPersonality.Tests;

public sealed class AttributesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("sp-attributes-").FullName;

    public void Dispose() => Directory.Delete(_root, true);

    // Asking Windows straight has to give the same answer .NET would, and null where nothing is.
    [Fact]
    public void AttributesMatchDotNetAndMissingIsNull()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "folder")).FullName;
        var file = Path.Combine(folder, "file.txt");
        File.WriteAllText(file, "x");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        foreach (var path in new[] { _root, folder, file, folder + "\\", file.Replace('\\', '/') })
            Assert.Equal(File.GetAttributes(path), Links.AttributesOf(path));
        Assert.Null(Links.AttributesOf(Path.Combine(_root, "nothing")));
        Assert.Null(Links.AttributesOf(Path.Combine(_root, "nothing", "below", "it.txt")));
        File.SetAttributes(file, FileAttributes.Normal);
    }
}
