using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Streamit.Desktop.ViewModels;

namespace Streamit.Desktop.Views;

/// <summary>
/// Lets a list's video rows be dragged to reorder them. The row lifts out of the list and follows
/// the pointer, its slot stays behind as a faint gap, and the other rows slide out of the way as it
/// passes them. Letting go drops it into the gap. A drag starts once the pointer has moved a little
/// with the button held, so a plain click still selects and the row's buttons still work.
/// </summary>
internal static class RowDragging
{
    /// <summary>How far the pointer moves, in pixels, before a press becomes a drag.</summary>
    private const double Threshold = 6;

    /// <summary>How faint the dragged row's gap is.</summary>
    private const double GapOpacity = 0.25;

    /// <summary>How close to the list's top or bottom, in pixels, the pointer scrolls it.</summary>
    private const double ScrollZone = 48;

    private static readonly TimeSpan Slide = TimeSpan.FromMilliseconds(180);

    /// <summary>
    /// Makes the rows of <paramref name="list"/> draggable. <paramref name="move"/> gets the dragged
    /// video's path and the row it passed over, whose place it takes.
    /// </summary>
    public static void Enable(ListBox list, Action<string, VideoItemViewModel> move) => _ = new Drag(list, move);

    private sealed class Drag
    {
        private readonly ListBox _list;
        private readonly Action<string, VideoItemViewModel> _move;
        private readonly DispatcherTimer _scroller;

        private VideoItemViewModel? _pressed;
        private Point _start;
        private VideoItemViewModel? _dragged;
        private double _grab;         // Where in the row it was grabbed, from the row's top
        private Image? _ghost;        // The row's picture, following the pointer
        private Point _pointer;       // The pointer, in the list's coordinates

        public Drag(ListBox list, Action<string, VideoItemViewModel> move)
        {
            _list = list;
            _move = move;
            _scroller = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Input, (_, _) => ScrollNearEdge());

            // Tunnelled, so they run before the list handles the press to select the row.
            list.AddHandler(InputElement.PointerPressedEvent, Pressed, RoutingStrategies.Tunnel);
            list.AddHandler(InputElement.PointerMovedEvent, Moved, RoutingStrategies.Tunnel);
            list.AddHandler(InputElement.PointerReleasedEvent, Released, RoutingStrategies.Tunnel);
            list.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) => Drop());
        }

        private void Pressed(object? sender, PointerPressedEventArgs args)
        {
            _pressed = args.GetCurrentPoint(_list).Properties.IsLeftButtonPressed ? RowOf(args.Source as Visual, stopAtButtons: true) : null;
            _start = args.GetPosition(_list);
        }

        private void Moved(object? sender, PointerEventArgs args)
        {
            _pointer = args.GetPosition(_list);
            if (_dragged is null)
            {
                var moved = _pointer - _start;
                if (_pressed is not { } item || !args.GetCurrentPoint(_list).Properties.IsLeftButtonPressed
                    || Math.Abs(moved.X) + Math.Abs(moved.Y) < Threshold)
                    return;

                Lift(item, args.Pointer);
            }

            args.Handled = true;
            Follow();
        }

        private void Released(object? sender, PointerReleasedEventArgs args)
        {
            _pressed = null;
            if (_dragged is null)
                return;

            args.Handled = true;
            args.Pointer.Capture(null);
            Drop();
        }

        /// <summary>Takes the row out of the list: a picture of it follows the pointer, a gap stays behind.</summary>
        private void Lift(VideoItemViewModel item, IPointer pointer)
        {
            if (_list.ContainerFromItem(item) is not Control row || OverlayLayer.GetOverlayLayer(_list) is not { } overlay)
                return;

            _dragged = item;
            _pressed = null;
            pointer.Capture(_list);

            var topLeft = row.TranslatePoint(default, _list) ?? default;
            _grab = _start.Y - topLeft.Y;

            var scale = TopLevel.GetTopLevel(_list)?.RenderScaling ?? 1;
            var picture = new RenderTargetBitmap(
                new PixelSize(Math.Max(1, (int)(row.Bounds.Width * scale)), Math.Max(1, (int)(row.Bounds.Height * scale))),
                new Vector(96 * scale, 96 * scale));
            picture.Render(row);

            _ghost = new Image
            {
                Source = picture,
                Width = row.Bounds.Width,
                Height = row.Bounds.Height,
                Opacity = 0.92,
                IsHitTestVisible = false,
                RenderTransform = new ScaleTransform(1.02, 1.02),
            };
            overlay.Children.Add(_ghost);

            ShowGap();
            _scroller.Start();
        }

        /// <summary>Moves the picture with the pointer, and the row into the slot under it.</summary>
        private void Follow()
        {
            if (_ghost is null || _dragged is not { } dragged || OverlayLayer.GetOverlayLayer(_list) is not { } overlay)
                return;

            // Held inside the list sideways, and from its top to its bottom, so it never wanders off.
            var listTop = _list.TranslatePoint(default, overlay) ?? default;
            var y = Math.Clamp(_pointer.Y - _grab, -_ghost.Height / 2, _list.Bounds.Height - _ghost.Height / 2);
            Canvas.SetLeft(_ghost, listTop.X + (_list.Bounds.Width - _ghost.Width) / 2);
            Canvas.SetTop(_ghost, listTop.Y + y);

            // The row under the middle of the picture: the dragged one takes its place.
            var middle = new Point(_list.Bounds.Width / 2, y + _ghost.Height / 2);
            if (_list.InputHitTest(middle) is Visual hit && RowOf(hit, stopAtButtons: false) is { } target && target != dragged)
                Rearrange(() => _move(dragged.Path, target));
        }

        /// <summary>Lets go: the row fades back into its gap.</summary>
        private void Drop()
        {
            _scroller.Stop();
            if (_ghost is { } ghost && OverlayLayer.GetOverlayLayer(_list) is { } overlay)
                overlay.Children.Remove(ghost);

            if (_dragged is { } dragged && _list.ContainerFromItem(dragged) is Control row)
                Fade(row, 1);

            _ghost = null;
            _dragged = null;
            _pressed = null;
        }

        /// <summary>
        /// Changes the list and slides every row from where it was to where it is now, so rows move
        /// out of the way instead of jumping.
        /// </summary>
        private void Rearrange(Action change)
        {
            var before = new Dictionary<object, double>();
            foreach (var row in _list.GetRealizedContainers())
                if (row.DataContext is { } item)
                    before[item] = row.Bounds.Y + Offset(row).Y;

            change();
            _list.UpdateLayout();

            foreach (var row in _list.GetRealizedContainers())
            {
                if (row.DataContext is not { } item || !before.TryGetValue(item, out var was))
                    continue;

                var offset = Offset(row);
                offset.Transitions = null;
                offset.Y = was - row.Bounds.Y;
                offset.Transitions = [new DoubleTransition { Property = TranslateTransform.YProperty, Duration = Slide, Easing = new CubicEaseOut() }];
                offset.Y = 0;
            }

            ShowGap();
        }

        /// <summary>The dragged row's slot shows faintly; every other row is solid.</summary>
        private void ShowGap()
        {
            foreach (var row in _list.GetRealizedContainers())
                Fade(row, row.DataContext == _dragged ? GapOpacity : 1);
        }

        /// <summary>Scrolls the list while the pointer is near its top or bottom, faster the closer it is.
        /// Above or below the list, the scroll is left alone. Without a drag in progress, the timer
        /// stops itself: a drag that ended without Drop (pointer released outside the window, say)
        /// must not leave the list scrolling on its own.</summary>
        private void ScrollNearEdge()
        {
            if (_dragged is null)
            {
                _scroller.Stop();
                return;
            }

            if (_list.Scroll is not ScrollViewer scroller)
                return;

            // The pointer can leave the list mid-drag (over the live section, say); only its
            // position inside the list counts for scrolling.
            if (_pointer.Y < 0 || _pointer.Y > _list.Bounds.Height)
                return;

            var speed = _pointer.Y < ScrollZone ? -(ScrollZone - _pointer.Y)
                : _pointer.Y > _list.Bounds.Height - ScrollZone ? _pointer.Y - (_list.Bounds.Height - ScrollZone)
                : 0;
            if (speed is 0)
                return;

            // Scroll only; no Follow here. Calling Follow after every scroll tick hit-tests and
            // rearranges, and the collection change re-realizes virtualized rows — at 60 ticks a
            // second that feedback loop makes the rows flicker. The pointer's own Moved events
            // call Follow, so the drop target still tracks the row under the pointer.
            scroller.Offset = scroller.Offset.WithY(Math.Clamp(scroller.Offset.Y + speed / 3, 0, scroller.ScrollBarMaximum.Y));
        }

        /// <summary>The row's slide, which every row gets once.</summary>
        private static TranslateTransform Offset(Control row)
        {
            if (row.RenderTransform is TranslateTransform offset)
                return offset;

            offset = new TranslateTransform();
            row.RenderTransform = offset;
            return offset;
        }

        private static void Fade(Control row, double opacity)
        {
            row.Transitions ??= [new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(140) }];
            row.Opacity = opacity;
        }

        /// <summary>The video row a visual belongs to; null between rows, or on a row's buttons when asked.</summary>
        private static VideoItemViewModel? RowOf(Visual? source, bool stopAtButtons)
        {
            for (var visual = source; visual is not null; visual = visual.GetVisualParent())
            {
                if (visual is ListBoxItem item)
                    return item.DataContext as VideoItemViewModel;
                if (stopAtButtons && visual is Button)
                    return null;
            }

            return null;
        }
    }
}
