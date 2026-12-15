using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Streamit.Desktop.Views;

public partial class ConfirmWindow : Window
{
    private bool _confirmed;

    public ConfirmWindow()
    {
        InitializeComponent();
    }

    /// <summary>Asks before going on; true when the user chose to.</summary>
    public static async Task<bool> ShowAsync(Window owner, string message)
    {
        var window = new ConfirmWindow { MessageText = { Text = message } };
        await window.ShowDialog(owner);
        return window._confirmed;
    }

    private void Ok(object? sender, RoutedEventArgs e)
    {
        _confirmed = true;
        Close();
    }

    private void Cancel(object? sender, RoutedEventArgs e) => Close();
}
