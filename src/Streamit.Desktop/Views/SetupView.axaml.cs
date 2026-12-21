using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Streamit.Desktop.ViewModels;

namespace Streamit.Desktop.Views;

public partial class SetupView : UserControl
{
    public SetupView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, DragOver);
        AddHandler(DragDrop.DropEvent, Drop);
        DragDrop.SetAllowDrop(this, true); // Files and folders from outside drop anywhere on the page
        RowDragging.Enable(PlaylistList, (path, target) => Model.MoveTo(path, Model.Videos.IndexOf(target)));

        // A dropdown asks to bring its selected item into view, and the request bubbles out of the
        // dropdown into the page, which chases it and scrolls the page while the dropdown stays
        // where it was — leaving it floating away from the combo box. A request whose target isn't
        // really inside the page, as a dropdown's item isn't, is dropped before it gets that far.
        PageContent.AddHandler(Control.RequestBringIntoViewEvent, (_, args) =>
        {
            if (args.TargetObject is { } target && !PageContent.IsVisualAncestorOf(target))
                args.Handled = true;
        });
    }

    private SetupViewModel Model => (SetupViewModel)DataContext!;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is SetupViewModel setup)
            setup.PickCategory = (heading, offersFallback) => TopLevel.GetTopLevel(this) is Window owner
                ? CategoryPickerWindow.ShowAsync(owner, setup.Twitch, heading, offersFallback)
                : Task.FromResult<CategoryChoice?>(null);
    }

    private async void AddFolders(object? sender, RoutedEventArgs args)
    {
        if (TopLevel.GetTopLevel(this) is not { } top)
            return;

        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            AllowMultiple = true,
            Title = "Add folders of videos",
        });

        foreach (var folder in folders)
            await Model.AddSourceAsync(folder.Path.LocalPath);
    }

    private async void SignInToTwitch(object? sender, RoutedEventArgs args)
    {
        if (TopLevel.GetTopLevel(this) is Window owner)
            await TwitchSignInWindow.ShowAsync(owner, Model.Twitch);
    }

    private async void AddYouTube(object? sender, RoutedEventArgs args)
    {
        if (TopLevel.GetTopLevel(this) is Window owner)
            await AddYouTubeWindow.ShowAsync(owner, Model);
    }

    private void DragOver(object? sender, DragEventArgs args) =>
        args.DragEffects = args.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;

    private async void Drop(object? sender, DragEventArgs args)
    {
        if (args.DataTransfer.TryGetFiles() is not { } files)
            return;

        var paths = files.Select(file => file.Path.LocalPath).ToList();

        // Dropped folders become sources, saved for later runs; dropped videos join this run's playlist.
        foreach (var folder in paths.Where(Directory.Exists))
            await Model.AddSourceAsync(folder);
        Model.AddVideos(paths.Where(File.Exists));
    }
}
