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

            sw.Restart();
            window.DataContext = vm;
            sw.Stop();
            System.Console.WriteLine($"[startup] set DataContext: {sw.ElapsedMilliseconds} ms");

            sw.Restart();
            desktop.MainWindow = window;
            sw.Stop();
            System.Console.WriteLine($"[startup] assign MainWindow (show): {sw.ElapsedMilliseconds} ms");

            // Measure the first render frame.
            Dispatcher.UIThread.Post(() =>
            {
                sw.Restart();
                Dispatcher.UIThread.Post(() =>
                {
                    sw.Stop();
                    System.Console.WriteLine($"[startup] first frame rendered: {sw.ElapsedMilliseconds} ms");
                }, DispatcherPriority.Render);
            }, DispatcherPriority.Background);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
