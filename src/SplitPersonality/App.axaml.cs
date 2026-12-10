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
            // SplitPersonality.exe [left folder] [right folder]
            var args = desktop.Args ?? [];
            desktop.MainWindow = new MainWindow(args.ElementAtOrDefault(0), args.ElementAtOrDefault(1));
        }

        base.OnFrameworkInitializationCompleted();
    }
}