using SplitPersonality.Core;

namespace SplitPersonality.Tests;

public sealed class ShortcutTests
{
    // A drive's shortcut is named after its letter and lands in the folder it was dropped on.
    [Fact]
    public void ADriveGetsItsLetterAsTheName()
    {
        var folder = Directory.CreateTempSubdirectory("sp-lnk").FullName;
        try
        {
            var made = Shortcuts.Create(@"C:\", folder);
            Assert.Equal(Path.Combine(folder, "C - Shortcut.lnk"), made);
        }
        finally { Directory.Delete(folder, true); }
    }
}
