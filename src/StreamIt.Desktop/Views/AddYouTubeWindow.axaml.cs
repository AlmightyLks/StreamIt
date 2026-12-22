using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using StreamIt.Desktop.ViewModels;
using StreamIt.Engine.YouTube;

namespace StreamIt.Desktop.Views;

public partial class AddYouTubeWindow : Window
{
    private SetupViewModel? _setup;
    private bool _added;

    public AddYouTubeWindow()
    {
        InitializeComponent();
    }

    private AddYouTubeViewModel Model => (AddYouTubeViewModel)DataContext!;

    /// <summary>Asks for a YouTube link and how to play it, and adds it to the setup's sources.</summary>
    public static async Task ShowAsync(Window owner, SetupViewModel setup)
    {
        var window = new AddYouTubeWindow { _setup = setup, DataContext = new AddYouTubeViewModel(setup.FindYtDlp) };
        window.Opened += (_, _) => window.UrlBox.Focus();
        await window.ShowDialog(owner);

        if (window._added && window.Model.Listing is { } listing)
            await setup.AddYouTubeSourceAsync(listing.Url, window.Model.Mode, listing.Title,
                tabs: listing.IsChannel ? window.Model.Tabs : YouTubeTabs.Videos);
    }

    private void UrlKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key is Key.Enter && Model.LookUpCommand.CanExecute(null))
            Model.LookUpCommand.Execute(null);
    }

    /// <summary>Picks the yt-dlp program by hand, remembers it, and looks the link up again.</summary>
    private async void LocateYtDlp(object? sender, RoutedEventArgs args)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Locate yt-dlp" });
        if (files is not [var file] || _setup is null)
            return;

        _setup.YtDlpPath = file.Path.LocalPath;
        if (YtDlp.Find(_setup.YtDlpPath) is not null && Model.LookUpCommand.CanExecute(null))
            await Model.LookUpCommand.ExecuteAsync(null);
    }

    private void Add(object? sender, RoutedEventArgs args)
    {
        _added = true;
        Close();
    }

    private void Cancel(object? sender, RoutedEventArgs args) => Close();
}
