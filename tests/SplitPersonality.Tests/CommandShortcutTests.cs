using Avalonia.Input;

namespace SplitPersonality.Tests;

public class CommandShortcutTests
{
    [Theory]
    [InlineData(Key.F4, KeyModifiers.None, true)]
    [InlineData(Key.F12, KeyModifiers.Shift, true)]
    [InlineData(Key.E, KeyModifiers.Control | KeyModifiers.Shift, true)]
    [InlineData(Key.K, KeyModifiers.Alt, true)]
    [InlineData(Key.E, KeyModifiers.None, false)]
    [InlineData(Key.E, KeyModifiers.Shift, false)]
    [InlineData(Key.Enter, KeyModifiers.None, false)]
    [InlineData(Key.LeftCtrl, KeyModifiers.Control, false)]
    public void ShortcutsNeedAFunctionKeyOrCtrlOrAlt(Key key, KeyModifiers modifiers, bool fine) =>
        Assert.Equal(fine, CustomCommands.ShortcutProblem(new KeyGesture(key, modifiers)) == null);

    [Fact]
    public void ProgramsBecomeCommands()
    {
        var old = new AppSettings(Programs: new ProgramSettings(@"C:\Program Files\Microsoft VS Code\Code.exe", "wt.exe -d \"{folder}\""),
            Display: new DisplaySettings(Toolbar: ["Back", "Terminal"], Menu: ["Edit", "Group:Copy|Terminal"]),
            Commands: [new CustomCommand("abc", "Mine", "x.exe")]);
        var moved = old.MovePrograms();
        Assert.Null(moved.Programs);
        var commands = moved.Commands!;
        Assert.Equal("Mine", commands[0].Name);
        var edit = commands[1];
        Assert.Equal("Edit in Code", edit.Name);
        Assert.Equal("\"C:\\Program Files\\Microsoft VS Code\\Code.exe\" {file}", edit.Command);
        Assert.Equal("F4", edit.Shortcut);
        var terminal = commands[2];
        Assert.Equal("wt.exe -d \"{folder}\"", terminal.Command);
        Assert.Equal(["Back", CustomCommands.Key(terminal)], moved.Display!.Toolbar!);
        Assert.Equal([CustomCommands.Key(edit), $"Group:Copy|{CustomCommands.Key(terminal)}"], moved.Display.Menu!);
    }

    [Fact]
    public void NothingToMoveChangesNothing()
    {
        var settings = new AppSettings(Commands: [new CustomCommand("abc", "Mine", "x.exe")]);
        Assert.Same(settings, settings.MovePrograms());
        var empty = new AppSettings(Programs: new ProgramSettings()).MovePrograms();
        Assert.Null(empty.Programs);
        Assert.Null(empty.Commands);
    }
}
