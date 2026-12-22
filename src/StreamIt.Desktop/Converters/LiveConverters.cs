using System.Globalization;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace StreamIt.Desktop.Converters;

/// <summary>Semi-bold while the video is on air, normal otherwise.</summary>
public sealed class BoolToWeightConverter : IValueConverter
{
    public static readonly BoolToWeightConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? FontWeight.SemiBold : (object)FontWeight.Normal;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        BindingOperations.DoNothing;
}

/// <summary>Connection health in colour: green while good, amber while it waits for video, red without data, grey while connecting.</summary>
public sealed class HealthToBrushConverter : IValueConverter
{
    public static readonly HealthToBrushConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => (value?.ToString()) switch
    {
        "Good" => new SolidColorBrush(Color.Parse("#5BD6A9")),
        "Waiting for video" => new SolidColorBrush(Color.Parse("#FFC15E")),
        "No data" or "Reconnecting" => new SolidColorBrush(Color.Parse("#FF6B6B")),
        _ => new SolidColorBrush(Color.Parse("#9D9AB0")),
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        BindingOperations.DoNothing;
}
