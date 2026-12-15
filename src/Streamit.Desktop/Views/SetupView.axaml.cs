using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Streamit.Desktop.ViewModels;

namespace Streamit.Desktop.Views;

public partial class SetupView : UserControl
{
    public SetupView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, DragOver);
        AddHandler(DragDrop.DropEvent, Drop);
    }

    private SetupViewModel Model => (SetupViewModel)DataContext!;

    private async void Browse(object? sender, RoutedEventArgs args)
    {
        if (TopLevel.GetTopLevel(this) is not { } top)
            return;

        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            AllowMultiple = false,
            Title = "Choose a folder of videos",
        });

        if (folders is [var folder])
            await Model.SetFolderAsync(folder.Path.LocalPath);
    }

    private void DragOver(object? sender, DragEventArgs args) =>
        args.DragEffects = args.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;

    private async void Drop(object? sender, DragEventArgs args)
    {
        if (args.DataTransfer.TryGetFiles() is not { } files)
            return;

        var paths = files.Select(file => file.Path.LocalPath).ToList();

        // One dropped folder becomes the video folder; anything else joins the playlist.
        if (paths.Count is 1 && Directory.Exists(paths[0]))
            await Model.SetFolderAsync(paths[0]);
        else
            Model.AddVideos(paths);
    }
}
