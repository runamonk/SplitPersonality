namespace SplitPersonality.Tests;

public sealed class CustomCommandTests
{
    private static readonly CommandContext Here = new(@"C:\Work\My Repo", @"D:\Out", @"C:\Work\My Repo\read me.txt",
        [@"C:\Work\My Repo\read me.txt", @"C:\Work\My Repo\a.txt"], @"D:\Out\old.txt");

    [Theory]
    [InlineData("git-bash.exe --cd={sourcepath}", "git-bash.exe --cd=\"C:\\Work\\My Repo\"")]
    [InlineData("tool {folder} {other}", "tool \"C:\\Work\\My Repo\" D:\\Out")]
    [InlineData("tool \"{folder}\"", "tool \"C:\\Work\\My Repo\"")]
    [InlineData("tool {destpath}", "tool D:\\Out")]
    [InlineData("tool {file} {name}", "tool \"C:\\Work\\My Repo\\read me.txt\" \"read me.txt\"")]
    [InlineData("tool {files}", "tool \"C:\\Work\\My Repo\\read me.txt\" \"C:\\Work\\My Repo\\a.txt\"")]
    [InlineData("pwsh -c \"& {Get-Date}\"", "pwsh -c \"& {Get-Date}\"")]
    [InlineData("TOOL {FOLDER}", "TOOL \"C:\\Work\\My Repo\"")]
    [InlineData("tool {foldername}", "tool \"My Repo\"")]
    [InlineData("ffmpeg -i {file} {basename}.mp3", "ffmpeg -i \"C:\\Work\\My Repo\\read me.txt\" \"read me\".mp3")]
    [InlineData("tool {ext}", "tool txt")]
    [InlineData("tool {row}:{column}", "tool 1:1")]
    [InlineData("tool {names}", "tool \"read me.txt\" a.txt")]
    [InlineData("docker cp {eachfile} box:/app/{name}", "docker cp \"C:\\Work\\My Repo\\read me.txt\" box:/app/\"read me.txt\"")]
    [InlineData("diff {file} {otherfile}", "diff \"C:\\Work\\My Repo\\read me.txt\" D:\\Out\\old.txt")]
    public void CodesAreFilledIn(string command, string expected) => Assert.Equal(expected, CustomCommands.Expand(command, Here).Line);

    [Fact]
    public void EditorsGetTheSearchPosition()
    {
        var here = Here with { Hit = new(12, 7, 12, ["      test"], 6, 4) };
        Assert.Equal(@"code --goto ""C:\Work\My Repo\read me.txt"":12:7",
            CustomCommands.Expand("code --goto {file}:{row}:{column}", here).Line);
        Assert.Equal(@"notepad++ -n12 -c7 ""C:\Work\My Repo\read me.txt""",
            CustomCommands.Expand("notepad++ -n{row} -c{column} {file}", here).Line);
    }

    // The menu in Settings only offers codes that really get filled in.
    [Fact]
    public void EveryCodeInTheMenuIsFilledIn()
    {
        foreach (var (_, codes) in CustomCommands.Codes)
        foreach (var (code, _) in codes)
        {
            var line = CustomCommands.Expand("x " + code, Here).Line;
            Assert.NotNull(line);
            Assert.DoesNotContain(code, line);
        }
    }

    [Fact]
    public void ADriveKeepsItsClosingQuote()
    {
        var root = Here with { Folder = @"C:\" };
        Assert.Equal(@"tool C:\", CustomCommands.Expand("tool {folder}", root).Line);
        Assert.Equal(@"tool ""C:\\""", CustomCommands.Expand("tool \"{folder}\"", root).Line);
    }

    [Fact]
    public void VariablesAreExpandedButNotInsidePaths()
    {
        Environment.SetEnvironmentVariable("SPLIT_TEST_TOOL", @"C:\Tools");
        var odd = Here with { Folder = @"C:\100%SPLIT_TEST_TOOL%" };
        Assert.Equal(@"C:\Tools\x.exe C:\100%SPLIT_TEST_TOOL%", CustomCommands.Expand("%SPLIT_TEST_TOOL%\\x.exe {folder}", odd).Line);
    }

    [Fact]
    public void ACodeWithNothingToStandForSaysWhat()
    {
        var nowhere = new CommandContext(null, null, null, []);
        Assert.Equal((null, "a folder on disk"), CustomCommands.Expand("tool {folder}", nowhere));
        Assert.Equal((null, "something picked"), CustomCommands.Expand("tool {files}", nowhere));
        Assert.Equal(("tool", null), CustomCommands.Expand("tool", nowhere));
    }

    [Fact]
    public void TheProgramIsFoundForItsIcon()
    {
        Assert.Equal(Path.Combine(Environment.SystemDirectory, "cmd.exe"), CustomCommands.Program("cmd /k echo hi"), ignoreCase: true);
        Assert.Equal(Path.Combine(Environment.SystemDirectory, "notepad.exe"), CustomCommands.Program($"\"{Environment.SystemDirectory}\\notepad.exe\" x"), ignoreCase: true);
        Assert.Null(CustomCommands.Program("no-such-program-anywhere --flag"));
    }

    [Fact]
    public void ListsDropDeletedCommands()
    {
        CustomCommand[] commands = [new("abc", "Echo", "cmd")];
        Assert.Equal(["Command:abc", "Up", "Path"], ToolbarItems.Parse(["Command:abc", "Command:gone", "Up", "Command:abc"], commands));
        Assert.Equal(["Separator", "Command:abc", "Separator", "Rename"], MenuItems.Parse(["Separator", "Command:abc", "Separator", "Rename", "Command:gone", "Nope"], commands));
    }

    [Fact]
    public void LinesOfButtonsParseSafely()
    {
        CustomCommand[] commands = [new("abc", "Echo", "cmd")];
        // The first version's own Copy, Move and Rename item turns into a line of buttons.
        Assert.Equal(["Group:CopyToOther|MoveToOther|Rename"], MenuItems.Parse(["CopyMoveRename"], commands));
        // Nothing shows twice, deleted commands and separators drop out, and a line of one is just that item.
        Assert.Equal(["Rename", "Group:Command:abc|Delete"],
            MenuItems.Parse(["Rename", "Group:Command:abc|Rename|Separator|Delete|Command:gone", "Group:Delete|Command:gone"], commands));
        Assert.Equal(["Open", "Edit"], MenuItems.Parse(["Group:Open", "Edit"], commands));
        Assert.Equal(MenuItems.MaxButtons, MenuItems.Members(MenuItems.Parse(["Group:Open|Edit|Copy|Cut|Paste|Rename|Delete"], commands)[0]).Length);
    }
}
