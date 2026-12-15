using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Streamit.Desktop.ViewModels;

namespace Streamit.Desktop.Views;

/// <summary>
/// Lets a list's video rows be dragged onto each other to reorder them. A drag starts once the
/// pointer has moved a little with the button held, so a plain click still selects and the row's
/// buttons still work.
/// </summary>
internal static class RowDragging
{
    private static readonly DataFormat<string> VideoFormat = DataFormat.CreateStringApplicationFormat("streamit-video");

    /// <summary>How far the pointer moves, in pixels, before a press becomes a drag.</summary>
    private const double Threshold = 6;

    /// <summary>
    /// Makes the rows of <paramref name="list"/> draggable. <paramref name="move"/> gets the dragged
    /// video's path and the row it was dropped on, whose place it takes.
    /// </summary>
    public static void Enable(ListBox list, Action<string, VideoItemViewModel> move)
    {
        DragDrop.SetAllowDrop(list, true);

        VideoItemViewModel? pressed = null;
        PointerPressedEventArgs? press = null;
        string? dragging = null;
        var start = default(Point);

        // Tunnelled, so they run before the list handles the press to select the row.
        list.AddHandler(InputElement.PointerPressedEvent, (_, args) =>
        {
            pressed = args.GetCurrentPoint(list).Properties.IsLeftButtonPressed ? ItemOf(args.Source as Visual) : null;
            press = args;
            start = args.GetPosition(list);
        }, RoutingStrategies.Tunnel);

        list.AddHandler(InputElement.PointerReleasedEvent, (_, _) => pressed = null, RoutingStrategies.Tunnel);

        list.AddHandler(InputElement.PointerMovedEvent, async (_, args) =>
        {
            if (pressed is not { } item || press is not { } trigger || dragging is not null
                || !args.GetCurrentPoint(list).Properties.IsLeftButtonPressed)
                return;

            var moved = args.GetPosition(list) - start;
            if (Math.Abs(moved.X) + Math.Abs(moved.Y) < Threshold)
                return;

            pressed = null;
            dragging = item.Path;
            try
            {
                var transfer = new DataTransferItem();
                transfer.Set(VideoFormat, item.Path);
                var data = new DataTransfer();
                data.Add(transfer);
                // Avalonia starts a drag from the press that began it.
                await DragDrop.DoDragDropAsync(trigger, data, DragDropEffects.Move);
            }
            finally
            {
                dragging = null;
            }
        }, RoutingStrategies.Tunnel);

        // Handled here, so the page's handler for files dropped from outside doesn't turn a row drag away.
        list.AddHandler(DragDrop.DragOverEvent, (_, args) =>
        {
            if (!args.DataTransfer.Contains(VideoFormat))
                return;

            args.DragEffects = dragging is not null && ItemOf(args.Source as Visual) is not null ? DragDropEffects.Move : DragDropEffects.None;
            args.Handled = true;
        });

        list.AddHandler(DragDrop.DropEvent, (_, args) =>
        {
            if (!args.DataTransfer.Contains(VideoFormat))
                return;

            args.Handled = true;
            if (dragging is { } path && ItemOf(args.Source as Visual) is { } target && target.Path != path)
                move(path, target);
        });
    }

    /// <summary>The video row under a press or a drop, or null on the row's buttons and between rows.</summary>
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
}
