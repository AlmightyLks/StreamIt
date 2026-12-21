using Avalonia.Controls;
using Avalonia.Interactivity;
using Streamit.Desktop.ViewModels;

namespace Streamit.Desktop.Views;

public partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();
    }

    /// <summary>Opens the settings as a modal over the owner window.</summary>
    public static async Task ShowAsync(Window owner, SetupViewModel model)
    {
        var window = new SettingsWindow { DataContext = model };
        await window.ShowDialog(owner);
    }

    private void Close(object? sender, RoutedEventArgs e) => Close();
}
