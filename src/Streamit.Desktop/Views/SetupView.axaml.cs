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
    private static readonly DataFormat<string> VideoFormat = DataFormat.CreateStringApplicationFormat("streamit-video");

    private string? _dragging;

    public SetupView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, DragOver);
        AddHandler(DragDrop.DropEvent, Drop);
        PlaylistList.AddHandler(PointerPressedEvent, StartDrag);
        PlaylistList.AddHandler(DragDrop.DragOverEvent, PlaylistDragOver);
        PlaylistList.AddHandler(DragDrop.DropEvent, PlaylistDrop);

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

    private void PlaylistDragOver(object? sender, DragEventArgs args) =>
        args.DragEffects = args.DataTransfer.Contains(VideoFormat) ? DragDropEffects.Move : DragDropEffects.None;

    private void PlaylistDrop(object? sender, DragEventArgs args)
    {
        if (_dragging is null || !args.DataTransfer.Contains(VideoFormat) || ItemOf(args.Source as Visual) is not { } target)
            return;

        Model.MoveTo(_dragging, Model.Videos.IndexOf(target));
    }

    /// <summary>The playlist item under a drag or a click, or null between the row's buttons.</summary>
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
