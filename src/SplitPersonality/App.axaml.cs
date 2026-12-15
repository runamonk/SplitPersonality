using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace SplitPersonality;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // SplitPersonality.exe [--new-window] [left folder] [right folder]
            var given = desktop.Args ?? [];
            var args = given.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
            desktop.MainWindow = new MainWindow(args.ElementAtOrDefault(0), args.ElementAtOrDefault(1), newWindow: given.Contains(Program.NewWindow) && !Program.OwnsSession);
        }

        base.OnFrameworkInitializationCompleted();
    }
}