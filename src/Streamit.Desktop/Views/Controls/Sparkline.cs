using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Streamit.Desktop.Views.Controls;

/// <summary>
/// A small filled line chart of one number over time, which the live view shows for the bitrate.
/// </summary>
public class Sparkline : Control
{
    public static readonly StyledProperty<IReadOnlyList<double>?> ValuesProperty =
        AvaloniaProperty.Register<Sparkline, IReadOnlyList<double>?>(nameof(Values));

    /// <summary>The samples, oldest first, drawn left to right.</summary>
    public IReadOnlyList<double>? Values
    {
        get => GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ValuesProperty)
            InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (Values is not { Count: > 1 } values || Bounds.Width is 0 or double.NaN || Bounds.Height is 0 or double.NaN)
            return;

        var lowest = values.Min();
        var highest = values.Max();
        if (highest - lowest < double.Epsilon)
            highest = lowest + 1;

        var width = Bounds.Width;
        var height = Bounds.Height;
        var inset = 2.0; // Keep the line and its fill inside the stroke
        var step = width / (values.Count - 1);

        Point At(int index) => new(
            index * step,
            inset + (height - inset * 2) * (1 - (values[index] - lowest) / (highest - lowest)));

        var line = new StreamGeometry();
        using (var face = line.Open())
        {
            face.BeginFigure(new Point(0, height), isFilled: true);
            face.LineTo(At(0));
            for (var i = 1; i < values.Count; i++)
                face.LineTo(At(i));
            face.LineTo(new Point(width, height));
            face.EndFigure(isClosed: true);
        }

        var accent = (Color?)Application.Current?.Resources["SystemAccentColor"] ?? Color.Parse("#9D6BFF");

        context.DrawGeometry(
            new SolidColorBrush(accent, 0.18),
            null,
            line);

        var points = values.Select((_, i) => At(i)).ToList();
        var stroke = new StreamGeometry();
        using (var face = stroke.Open())
        {
            face.BeginFigure(points[0], isFilled: false);
            for (var i = 1; i < points.Count; i++)
                face.LineTo(points[i]);
            face.EndFigure(isClosed: false);
        }

        context.DrawGeometry(null, new Pen(new SolidColorBrush(accent, 0.9), 1.8, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), stroke);
    }
}
