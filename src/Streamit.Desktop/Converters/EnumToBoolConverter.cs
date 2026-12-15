using System.Globalization;
using Avalonia.Data;
using Avalonia.Data.Converters;

namespace Streamit.Desktop.Converters;

/// <summary>
/// Checks a radio button while its bound enum value is the one named in ConverterParameter.
/// </summary>
public sealed class EnumToBoolConverter : IValueConverter
{
    public static readonly EnumToBoolConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.OrdinalIgnoreCase)
            ? true
            : (object)BindingOperations.DoNothing;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true && parameter is { } choice
            ? Enum.Parse(targetType, choice.ToString()!)
            : BindingOperations.DoNothing;
}
