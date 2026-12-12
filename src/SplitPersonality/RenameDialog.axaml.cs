using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using SplitPersonality.Core;

namespace SplitPersonality;

// One line of the preview: the item, whether it takes part, and what it would become.
public sealed class RenameRow(FileEntry entry) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    internal event Action? CheckedChanged;
    public FileEntry Entry { get; } = entry;
    public string Name => Entry.Name;

    private bool _checked = true;
    public bool Checked
    {
        get => _checked;
        set { if (_checked == value) return; _checked = value; Changed(); CheckedChanged?.Invoke(); }
    }

    private string _newName = entry.Name;
    public string NewName { get => _newName; private set { _newName = value; Changed(); Changed(nameof(NewOpacity)); } }
    private string? _problem;
    public string? Problem { get => _problem; private set { _problem = value; Changed(); Changed(nameof(HasProblem)); Changed(nameof(ProblemText)); Changed(nameof(NewOpacity)); } }
    public bool HasProblem => Problem != null;
    public string ProblemText => Problem == null ? "" : $"{NewName}: {Problem}";
    public bool Changes => Checked && Problem == null && NewName != Name;
    public double NewOpacity => Changes ? 1 : 0.45;

    internal void Show(string newName, string? problem) { NewName = newName; Problem = problem; }

    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public partial class RenameDialog : Window
{
    // The last way of renaming, so a second batch starts from it. Kept while SP runs, not saved.
    private static RenameRule _last = new();

    // The codes for the new name, grouped as in the custom command box's right-click menu.
    internal static readonly (string Group, (string Code, string About)[] Codes)[] Codes =
    [
        ("Put back", [("*", "What the old name's * picked up, in order"), ("?", "What the old name's ? picked up")]),
        ("Numbers", [("[#]", "1, 2, 3"), ("[##]", "01, 02, 03"), ("[###]", "001, 002, 003")]),
        ("From the old item", [("[name]", "Its name without the extension"), ("[ext]", "Its extension, without the dot"),
            ("[date]", "Date modified, 2026-12-12"), ("[time]", "Time modified, 14-30-05"), ("[folder]", "The folder it's in")]),
    ];

    // Whole patterns to start from: (what it does, old name, new name), all wildcards.
    internal static readonly (string About, string Old, string New)[] Examples =
    [
        ("Number first: 1 beach.jpg", "*", "[#] *"),
        ("Number after the name: beach 1.jpg", "*", "* [#]"),
        ("Text and a padded number: Trip 001 - beach.jpg", "*", "Trip [###] - *"),
        ("Just a padded number: 01.jpg", "*", "[##]"),
        ("Date first: 2026-12-12 beach.jpg", "*", "[date] *"),
        ("Number inside: IMG_sunset → IMG_01_sunset", "IMG_*", "IMG_[##]_*"),
    ];

    private readonly List<RenameRow> _rows = [];
    private IReadOnlyList<RenamePlan> _plans = [];
    private bool _filling;

    public RenameDialog()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
            // Enter renames from the boxes; on a button it presses that button, so Cancel still cancels.
            else if (e.Key == Key.Enter && e.Source is TextBox) { e.Handled = true; Rename(); }
        }, RoutingStrategies.Tunnel);
        Opened += (_, _) => { NewBox.Focus(); NewBox.SelectAll(); };
    }

    internal RenameDialog(IReadOnlyList<FileEntry> entries) : this()
    {
        TitleText.Text = $"Rename {entries.Count} items";
        foreach (var entry in entries)
        {
            var row = new RenameRow(entry);
            row.CheckedChanged += Update;
            _rows.Add(row);
        }
        PreviewList.ItemsSource = _rows;
        Fill(_last);
        ModeChoice.SelectionChanged += (_, _) => ModeChanged();
        foreach (var box in new[] { OldBox, NewBox }) box.TextChanged += (_, _) => Update();
        foreach (var box in new[] { IgnoreExtension, MatchCase, OnlyChanges }) box.IsCheckedChanged += (_, _) => Update();
        CaseChoice.SelectionChanged += (_, _) => Update();
        NumberFrom.ValueChanged += (_, _) => Update();
        NumberStep.ValueChanged += (_, _) => Update();
        AllBox.IsCheckedChanged += (_, _) =>
        {
            if (_filling) return;
            _filling = true;
            foreach (var row in _rows) row.Checked = AllBox.IsChecked == true;
            _filling = false;
            Update();
        };
        TokenButton.Flyout = CodeMenu(null);
        NewBox.ContextFlyout = CodeMenu(NewBox);
        OldBox.ContextFlyout = WildcardMenu();
        Update();
    }

    internal RenameRule Rule => new(
        (RenameMode)Math.Max(0, ModeChoice.SelectedIndex), OldBox.Text ?? "", NewBox.Text ?? "",
        MatchCase.IsChecked == true, IgnoreExtension.IsChecked == true, (RenameCase)Math.Max(0, CaseChoice.SelectedIndex),
        (int)(NumberFrom.Value ?? 1), (int)(NumberStep.Value ?? 1));

    internal IReadOnlyList<RenameRow> Rows => _rows;

    private void Fill(RenameRule rule)
    {
        _filling = true;
        ModeChoice.SelectedIndex = (int)rule.Mode;
        OldBox.Text = rule.Old;
        NewBox.Text = rule.New;
        MatchCase.IsChecked = rule.MatchCase;
        IgnoreExtension.IsChecked = rule.IgnoreExtension;
        CaseChoice.SelectedIndex = (int)rule.Case;
        NumberFrom.Value = rule.NumberFrom;
        NumberStep.Value = rule.NumberStep;
        _filling = false;
        Labels();
    }

    // Wildcards start from * → *; the other two start empty, since a * there means a real star.
    private void ModeChanged()
    {
        if (_filling) return;
        var wildcard = ModeChoice.SelectedIndex == 0;
        _filling = true;
        if (wildcard && string.IsNullOrEmpty(OldBox.Text) && string.IsNullOrEmpty(NewBox.Text)) { OldBox.Text = "*"; NewBox.Text = "*"; }
        else if (!wildcard && OldBox.Text == "*" && NewBox.Text == "*") { OldBox.Text = ""; NewBox.Text = ""; }
        _filling = false;
        Labels();
        Update();
    }

    private void Labels()
    {
        var (old, @new, hint) = ModeChoice.SelectedIndex switch
        {
            1 => ("Find", "Replace with", "Replaces the text everywhere it appears in each name."),
            2 => ("Pattern", "Replace with", "A .NET regular expression. Use $1, $2 in the new name for what the groups caught."),
            _ => ("Old name", "New name", "Each * or ? in the old name picks up text that the * or ? in the new name puts back, in order. * to * keeps names as they are."),
        };
        OldLabel.Text = old;
        NewLabel.Text = @new;
        AutomationProperties.SetName(OldBox, old);
        AutomationProperties.SetName(NewBox, @new);
        HintText.Text = hint + " Insert adds a number, the date or other details.";
    }

    private void Update()
    {
        if (_filling) return;
        var picked = _rows.Where(r => r.Checked).ToList();
        string? error = null;
        try
        {
            _plans = BatchRename.Preview(picked.Select(r => new RenameSource(r.Entry.Path, r.Entry.IsFolder, r.Entry.Modified)).ToList(), Rule);
        }
        catch (ArgumentException e) { _plans = []; error = e.Message; }
        var byPath = _plans.ToDictionary(p => p.Source.Path, StringComparer.OrdinalIgnoreCase);
        foreach (var row in _rows)
        {
            if (row.Checked && byPath.TryGetValue(row.Entry.Path, out var plan)) row.Show(plan.NewName, plan.Problem);
            else row.Show(row.Name, null);
        }
        _filling = true;
        AllBox.IsChecked = picked.Count == _rows.Count;
        _filling = false;
        PreviewList.ItemsSource = OnlyChanges.IsChecked == true ? _rows.Where(r => !r.Checked || r.Changes || r.HasProblem).ToList() : _rows;

        var changes = _plans.Count(p => p.Changes);
        var problems = _plans.Count(p => p.Problem != null);
        var will = changes == 0 ? "" : changes == 1 ? "1 item will be renamed. " : $"{changes} items will be renamed. ";
        var cant = problems == 0 ? "" : (problems == 1 ? "1 can't be" : $"{problems} can't be") + (changes > 0 ? " and will be left alone; " : "; ") + "see why in red.";
        StatusText.Text = error ?? (changes + problems == 0 ? "Nothing would change." : (will + cant).Trim());
        if (error != null || problems > 0) StatusText.Foreground = Brush("AppErrorBrush");
        else StatusText.ClearValue(TextBlock.ForegroundProperty);
        RenameButton.IsEnabled = error == null && changes > 0;
    }

    private IBrush? Brush(string key) => this.TryFindResource(key, ActualThemeVariant, out var value) ? value as IBrush : null;

    // Cut, Copy and Paste for the box (the Insert button has none), then the codes by group and the examples.
    private MenuFlyout CodeMenu(TextBox? box)
    {
        var menu = new MenuFlyout { Placement = box == null ? PlacementMode.BottomEdgeAlignedRight : PlacementMode.Pointer };
        if (box != null) AddEditing(menu, box);
        foreach (var (group, codes) in Codes)
        {
            var sub = new MenuItem { Header = group };
            foreach (var (code, about) in codes)
                sub.Items.Add(CodeItem(code, about, () => Insert(code)));
            menu.Items.Add(sub);
        }
        var examples = new MenuItem { Header = "Examples" };
        foreach (var (about, old, @new) in Examples)
        {
            var item = new MenuItem { Header = about };
            item.Click += (_, _) => UseExample(old, @new);
            examples.Items.Add(item);
        }
        menu.Items.Add(examples);
        return menu;
    }

    // Cut, Copy, Paste, and * and ? while wildcards are on.
    private MenuFlyout WildcardMenu()
    {
        var menu = new MenuFlyout();
        AddEditing(menu, OldBox);
        var separator = new Separator();
        var any = CodeItem("*", "Any text, picked up for the new name", () => Insert("*", OldBox));
        var one = CodeItem("?", "Any one character, picked up too", () => Insert("?", OldBox));
        menu.Items.Add(separator);
        menu.Items.Add(any);
        menu.Items.Add(one);
        menu.Opening += (_, _) => separator.IsVisible = any.IsVisible = one.IsVisible = ModeChoice.SelectedIndex == 0;
        return menu;
    }

    private static void AddEditing(MenuFlyout menu, TextBox box)
    {
        MenuItem Edit(string header, string gesture, Action action, Func<bool> can)
        {
            var item = new MenuItem { Header = header, InputGesture = KeyGesture.Parse(gesture) };
            item.Click += (_, _) => action();
            menu.Opening += (_, _) => item.IsEnabled = can();
            return item;
        }
        menu.Items.Add(Edit("Cut", "Ctrl+X", box.Cut, () => box.CanCut));
        menu.Items.Add(Edit("Copy", "Ctrl+C", box.Copy, () => box.CanCopy));
        menu.Items.Add(Edit("Paste", "Ctrl+V", box.Paste, () => box.CanPaste));
        menu.Items.Add(new Separator());
    }

    private MenuItem CodeItem(string code, string about, Action insert)
    {
        var item = new MenuItem
        {
            Header = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 12, Children =
                {
                    new TextBlock { Text = code, FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"), MinWidth = 60 },
                    new TextBlock { Text = about, Opacity = 0.65 }
                }
            }
        };
        item.Click += (_, _) => insert();
        return item;
    }

    private void UseExample(string old, string @new)
    {
        _filling = true;
        ModeChoice.SelectedIndex = 0;
        OldBox.Text = old;
        NewBox.Text = @new;
        _filling = false;
        Labels();
        Update();
        NewBox.Focus();
        NewBox.CaretIndex = @new.Length;
    }

    private void Insert(string token) => Insert(token, NewBox);

    private static void Insert(string token, TextBox box)
    {
        var text = box.Text ?? "";
        var at = Math.Clamp(box.CaretIndex, 0, text.Length);
        var start = Math.Min(box.SelectionStart, box.SelectionEnd);
        var end = Math.Max(box.SelectionStart, box.SelectionEnd);
        if (end > start && end <= text.Length) { text = text.Remove(start, end - start); at = start; }
        box.Text = text.Insert(at, token);
        box.Focus();
        box.CaretIndex = at + token.Length;
    }

    private void Reset_Click(object? sender, RoutedEventArgs e)
    {
        Fill(new RenameRule());
        Update();
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close();

    private void Rename_Click(object? sender, RoutedEventArgs e) => Rename();

    private void Rename()
    {
        if (!RenameButton.IsEnabled) return;
        _last = Rule;
        Close(_plans.Where(p => p.Changes).ToList());
    }
}
