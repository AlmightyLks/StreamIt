using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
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
            var window = new MainWindow(settings);
            desktop.MainWindow = window;

            // Load the ViewModel after the window is shown, so the window appears immediately.
            Dispatcher.UIThread.Post(() => window.DataContext = new MainViewModel(settings));
        }

        base.OnFrameworkInitializationCompleted();
    }
}
