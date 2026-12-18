using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Markup.Xaml;

namespace SplitPersonality;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        // Menus show shortcuts the way the rest of the app writes them ("Del", not Avalonia's "Delete").
        TemplatedControl.TemplateAppliedEvent.AddClassHandler<MenuItem>((item, e) =>
        {
            if (item.InputGesture is { } gesture && e.NameScope.Find<TextBlock>("PART_InputGestureText") is { } text)
                text.Text = CustomCommands.KeyText(gesture);
        });
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // SplitPersonality.exe [--new-window] [left folder] [right folder]
            var given = desktop.Args ?? [];
#if WINDOWS
            if (given is [TaskbarPin.RequestSwitch, _])
            {
                desktop.MainWindow = TaskbarPin.PromptWindow(desktop);
                base.OnFrameworkInitializationCompleted();
                return;
            }
#endif
            var args = given.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
            desktop.MainWindow = new MainWindow(args.ElementAtOrDefault(0), args.ElementAtOrDefault(1), newWindow: given.Contains(Program.NewWindow) && !Program.OwnsSession);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
