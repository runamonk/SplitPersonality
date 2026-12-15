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

    // Everything a shortcut holds survives a write and a read back.
    [Fact]
    public void ShortcutDetailsCanBeChangedAndReadBack()
    {
        var folder = Directory.CreateTempSubdirectory("sp-lnk").FullName;
        try
        {
            var made = Shortcuts.Create(Environment.SystemDirectory, folder);
            var info = Shortcuts.Read(made);
            Assert.Equal(Environment.SystemDirectory, info.Target, ignoreCase: true);
            var notepad = Path.Combine(Environment.SystemDirectory, "notepad.exe");
            var edited = info with { Target = notepad, Arguments = "/A \"x y.txt\"", StartIn = folder, Show = 7, Comment = "hello",
                IconFile = Path.Combine(Environment.SystemDirectory, "shell32.dll"), IconIndex = 3, RunAsAdmin = true };
            Shortcuts.Write(made, edited);
            var back = Shortcuts.Read(made);
            Assert.Equal(notepad, back.Target, ignoreCase: true);
            Assert.Equal(edited.Arguments, back.Arguments);
            Assert.Equal(folder, back.StartIn, ignoreCase: true);
            Assert.Equal(7, back.Show);
            Assert.Equal("hello", back.Comment);
            Assert.Equal(3, back.IconIndex);
            Assert.True(back.RunAsAdmin);
            Shortcuts.Write(made, back with { RunAsAdmin = false });
            Assert.False(Shortcuts.Read(made).RunAsAdmin);
        }
        finally { Directory.Delete(folder, true); }
    }
}
