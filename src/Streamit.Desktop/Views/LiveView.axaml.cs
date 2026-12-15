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
    private static readonly DataFormat<string> VideoFormat = DataFormat.CreateStringApplicationFormat("streamit-video");

    private string? _dragging;

    public LiveView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, DragOver);
        AddHandler(DragDrop.DropEvent, Drop);
        QueueList.AddHandler(PointerPressedEvent, StartDrag);
        QueueList.AddHandler(DragDrop.DragOverEvent, QueueDragOver);
        QueueList.AddHandler(DragDrop.DropEvent, QueueDrop);
    }

    private LiveViewModel Model => (LiveViewModel)DataContext!;

    private async void StartDrag(object? sender, PointerPressedEventArgs args)
    {
        // Don't drag from the row's buttons, and only with the left button.
        if (args.GetCurrentPoint(this).Properties.IsLeftButtonPressed is not true
            || ItemOf(args.Source as Visual) is not { } item)
            return;

        var transfer = new DataTransferItem();
        transfer.Set(VideoFormat, item.Path);
        var data = new DataTransfer();
        data.Add(transfer);

        _dragging = item.Path;
        await DragDrop.DoDragDropAsync(args, data, DragDropEffects.Move);
        _dragging = null;
    }

    private void QueueDragOver(object? sender, DragEventArgs args) =>
        args.DragEffects = args.DataTransfer.Contains(VideoFormat) ? DragDropEffects.Move : DragDropEffects.None;

    private void QueueDrop(object? sender, DragEventArgs args)
    {
        if (_dragging is null || !args.DataTransfer.Contains(VideoFormat) || ItemOf(args.Source as Visual) is not { } target)
            return;

        Model.MoveTo(_dragging, Model.Queue.IndexOf(target));
    }

    /// <summary>The queue item under a drag or a click, or null between the row's buttons.</summary>
    private static VideoItemViewModel? ItemOf(Visual? source)
    {
        for (var visual = source; visual is not null; visual = visual.GetVisualParent())
        {
            if (visual is ListBoxItem item)
                return item.DataContext as VideoItemViewModel;
            if (visual is Button)
                return null;
        }

        return null;
    }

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
