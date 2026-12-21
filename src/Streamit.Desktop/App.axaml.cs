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
        var sw = System.Diagnostics.Stopwatch.StartNew();
        AvaloniaXamlLoader.Load(this);
        sw.Stop();
        System.Console.WriteLine($"[startup] App.Initialize: {sw.ElapsedMilliseconds} ms");
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var settings = AppSettings.Load();
            sw.Stop();
            System.Console.WriteLine($"[startup] AppSettings.Load: {sw.ElapsedMilliseconds} ms");

            sw.Restart();
            var window = new MainWindow(settings);
            sw.Stop();
            System.Console.WriteLine($"[startup] new MainWindow: {sw.ElapsedMilliseconds} ms");

            sw.Restart();
            var vm = new MainViewModel(settings);
            sw.Stop();
            System.Console.WriteLine($"[startup] new MainViewModel: {sw.ElapsedMilliseconds} ms");

            window.DataContext = vm;
            desktop.MainWindow = window;
        }

        base.OnFrameworkInitializationCompleted();
    }
}
