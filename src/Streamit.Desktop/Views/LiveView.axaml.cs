using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Streamit.Desktop.ViewModels;

namespace Streamit.Desktop.Views;

public partial class LiveView : UserControl
{
    public LiveView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, DragOver);
        AddHandler(DragDrop.DropEvent, Drop);
        DragDrop.SetAllowDrop(this, true); // Files and folders from outside drop anywhere on the page
        RowDragging.Enable(QueueList, (path, target) => Model.MoveTo(path, Model.Queue.IndexOf(target)));
    }

    private LiveViewModel Model => (LiveViewModel)DataContext!;

    private async void AddVideos(object? sender, RoutedEventArgs args)
    {
        if (TopLevel.GetTopLevel(this) is not { } top)
            return;

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = true,
            Title = "Add videos to the queue",
            FileTypeFilter = [new FilePickerFileType("Videos")
            {
                Patterns = ["*.mp4", "*.mkv", "*.mov", "*.webm", "*.avi", "*.flv", "*.ts", "*.m4v"],
            }],
        });

        foreach (var file in files)
            Model.Add(file.Path.LocalPath);
    }

    private void DragOver(object? sender, DragEventArgs args) =>
        args.DragEffects = args.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;

    private void Drop(object? sender, DragEventArgs args)
    {
        if (args.DataTransfer.TryGetFiles() is not { } files)
            return;

        foreach (var file in files.Where(file => File.Exists(file.Path.LocalPath)))
            Model.Add(file.Path.LocalPath);
    }
}
