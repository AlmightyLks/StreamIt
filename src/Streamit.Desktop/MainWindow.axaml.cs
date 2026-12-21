using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Streamit.Desktop.Services;
using Streamit.Desktop.ViewModels;
using Streamit.Desktop.Views;

namespace Streamit.Desktop;

public partial class MainWindow : Window
{
    private readonly TrayIcon _trayIcon;
    private bool _reallyClose;

    public MainWindow()
        : this(null)
    {
    }

    public MainWindow(AppSettings? settings)
    {
        InitializeComponent();

        // The last window size, so the app opens the way it was left.
        if (settings is { Width: { } width, Height: { } height })
        {
            Width = width;
            Height = height;
            if (settings.Maximized is true)
                WindowState = WindowState.Maximized;
        }

        _trayIcon = new TrayIcon
        {
            Icon = MakeIcon(Color.Parse("#9D6BFF")),
            ToolTipText = "Streamit",
        };

        var show = new NativeMenuItem("Show Streamit");
        show.Click += (_, _) => ShowFromTray();
        var quit = new NativeMenuItem("Quit");
        quit.Click += async (_, _) => await QuitAsync();
        _trayIcon.Menu = [show, new NativeMenuItemSeparator(), quit];

        TrayIcon.SetIcons(Application.Current!, [_trayIcon]);
        _trayIcon.Clicked += (_, _) => ShowFromTray();
        WatchLive();
    }

    /// <summary>
    /// The tray keeps watch while the window is away, in the health's colour.
    /// </summary>
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        WatchLive();
    }

    private LiveViewModel? _watchedLive;

    private void WatchLive()
    {
        if (DataContext is not MainViewModel { Live: { } live } vm || ReferenceEquals(_watchedLive, live))
            return;

        _watchedLive = live;

        vm.Setup.Confirm = (message, action, destructive) => ConfirmWindow.ShowAsync(this, message, action, destructive);

        // Sources are saved as soon as they change, not only on close, so a crash doesn't lose them.
        vm.Setup.SourcesChanged += (_, _) => SaveSettings();
        vm.Setup.Twitch.Changed += (_, _) => SaveSettings();
        live.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not nameof(LiveViewModel.Health))
                return;

            _trayIcon.ToolTipText = $"Streamit — {live.Health}";
            _trayIcon.Icon = MakeIcon(live.Health switch
            {
                "Good" => Color.Parse("#5BD6A9"),
                "Waiting for video" => Color.Parse("#FFC15E"),
                "No data" or "Reconnecting" => Color.Parse("#FF6B6B"),
                _ => Color.Parse("#9D6BFF"),
            });
        };
    }

    /// <summary>Saves the window size and the setup, so the next run starts from here.</summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        SaveSettings();

        // While streaming, the window goes to the tray and the stream keeps running.
        if (!_reallyClose && DataContext is MainViewModel { IsLive: true })
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnClosing(e);
    }

    /// <summary>The project's home on GitHub, opened from the rail.</summary>
    private static readonly Uri GitHub = new("https://github.com/AlmightyLks/streamit");

    private async void OpenGitHub(object? sender, Avalonia.Interactivity.RoutedEventArgs args) =>
        await Launcher.LaunchUriAsync(GitHub);

    private void ShowFromTray()
    {
        Show();
        WindowState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
        Activate();
    }

    private async Task QuitAsync()
    {
        _reallyClose = true;
        if (DataContext is MainViewModel { IsLive: true } vm)
            await vm.StopAsync();
        Close();
    }

    private void SaveSettings()
    {
        if (DataContext is not MainViewModel vm)
            return;

        var settings = vm.Setup.Capture() with
        {
            Width = Width,
            Height = Height,
            Maximized = WindowState is WindowState.Maximized,
        };
        settings.Save();
    }

    private static WindowIcon MakeIcon(Color color)
    {
        using var bitmap = new RenderTargetBitmap(new PixelSize(32, 32), new Vector(96, 96));
        using (var context = bitmap.CreateDrawingContext())
        {
            context.DrawEllipse(new SolidColorBrush(color), null, new Point(16, 16), 10, 10);
        }

        return new WindowIcon(bitmap);
    }
}
