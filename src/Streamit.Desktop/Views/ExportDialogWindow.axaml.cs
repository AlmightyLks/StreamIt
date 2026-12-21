using Avalonia.Controls;
using Avalonia.Interactivity;
using Streamit.Desktop.Services;

namespace Streamit.Desktop.Views;

public partial class ExportDialogWindow : Window
{
    private ExportOptions? _result;

    public ExportDialogWindow()
    {
        InitializeComponent();
    }

    /// <summary>Asks how to export; the choices, or null when cancelled.</summary>
    public static async Task<ExportOptions?> ShowAsync(Window owner)
    {
        var window = new ExportDialogWindow();
        await window.ShowDialog(owner);
        return window._result;
    }

    private void Ok(object? sender, RoutedEventArgs e)
    {
        _result = new ExportOptions(SecretsBox.IsChecked == true);
        Close();
    }

    private void Cancel(object? sender, RoutedEventArgs e) => Close();
}
