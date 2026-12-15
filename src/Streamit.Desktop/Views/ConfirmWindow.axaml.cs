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

    /// <summary>
    /// Asks before going on; true when the user chose to. <paramref name="action"/> names the button
    /// that goes on, in red when it can't be undone.
    /// </summary>
    public static async Task<bool> ShowAsync(Window owner, string message, string action, bool destructive = false)
    {
        var window = new ConfirmWindow { MessageText = { Text = message } };
        window.OkButton.Content = action;
        window.OkButton.Classes.Add(destructive ? "danger" : "accent");
        window.OkButton.Classes.Add("compact");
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
