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

    // A command line typed into Target is split the way Explorer splits it, and saves.
    [Fact]
    public void ACommandLineInTargetIsSplitIntoProgramAndArguments()
    {
        var folder = Directory.CreateTempSubdirectory("sp lnk").FullName;
        try
        {
            var script = Path.Combine(folder, "start it.cmd");
            File.WriteAllText(script, "@echo hi");
            var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");

            var (target, arguments) = MainWindow.SplitTarget($"cmd.exe /c \"{script}\"", "");
            Assert.Equal(cmd, target, ignoreCase: true);
            Assert.Equal($"/c \"{script}\"", arguments);
            // Unquoted with spaces: the longest start that exists is the program, and old arguments stay after.
            Assert.Equal((script, "-x -y"), MainWindow.SplitTarget($"{script} -x", "-y"));
            Assert.Equal((script, "-x"), MainWindow.SplitTarget($"\"{script}\" -x", ""));
            // Something real is left alone.
            Assert.Equal((script, "-y"), MainWindow.SplitTarget(script, "-y"));

            var made = Shortcuts.Create(script, folder);
            Shortcuts.Write(made, Shortcuts.Read(made) with { Target = target, Arguments = arguments });
            var back = Shortcuts.Read(made);
            Assert.Equal(cmd, back.Target, ignoreCase: true);
            Assert.Equal(arguments, back.Arguments);
        }
        finally { Directory.Delete(folder, true); }
    }
}
