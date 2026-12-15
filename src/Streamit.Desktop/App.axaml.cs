using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Streamit.Desktop.Services;
using Streamit.Desktop.ViewModels;

namespace Streamit.Desktop;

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
            var settings = AppSettings.Load();
            desktop.MainWindow = new MainWindow(settings) { DataContext = new MainViewModel(settings) };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
