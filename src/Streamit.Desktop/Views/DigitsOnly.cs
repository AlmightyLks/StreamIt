using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Streamit.Desktop.Views;

/// <summary>
/// Lets a text box take whole numbers only: typed text that isn't all digits is turned
/// away and pasted text is stripped to its digits, so minus signs, decimals and letters never get in. Set <c>DigitsOnly.IsEnabled="True"</c>.
/// </summary>
public static class DigitsOnly
{
    public static readonly AttachedProperty<bool> IsEnabledProperty =
        AvaloniaProperty.RegisterAttached<TextBox, bool>("IsEnabled", typeof(DigitsOnly));

    static DigitsOnly()
    {
        IsEnabledProperty.Changed.AddClassHandler<TextBox>((box, args) =>
        {
            if (args.GetNewValue<bool>())
            {
                box.AddHandler(InputElement.TextInputEvent, OnTextInput, RoutingStrategies.Tunnel);
                box.TextChanged += OnTextChanged;
            }
            else
            {
                box.RemoveHandler(InputElement.TextInputEvent, OnTextInput);
                box.TextChanged -= OnTextChanged;
            }
        });
    }

    public static bool GetIsEnabled(TextBox box) => box.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(TextBox box, bool value) => box.SetValue(IsEnabledProperty, value);

    private static bool AllDigits(string? text) => !string.IsNullOrEmpty(text) && text.All(char.IsAsciiDigit);

    private static void OnTextInput(object? sender, TextInputEventArgs args)
    {
        if (!AllDigits(args.Text))
            args.Handled = true;
    }

    /// <summary>Strips whatever got in another way, like a paste or a drop, so "1,920 px" leaves 1920.</summary>
    private static void OnTextChanged(object? sender, TextChangedEventArgs args)
    {
        if (sender is not TextBox { Text: { } text } box || text.All(char.IsAsciiDigit))
            return;

        var caret = box.CaretIndex - text[..Math.Min(box.CaretIndex, text.Length)].Count(c => !char.IsAsciiDigit(c));
        box.Text = string.Concat(text.Where(char.IsAsciiDigit));
        box.CaretIndex = caret;
    }
}
