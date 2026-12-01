using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Clear.Appearance;

namespace ClearArchive.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        WindowCorners.Register();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            desktop.MainWindow = window;
            if (desktop.Args is [var path, ..] && !string.IsNullOrWhiteSpace(path))
                window.Opened += async (_, _) => await window.OpenArchiveAsync(path);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
