using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using StreamIt.Desktop.ViewModels;

namespace StreamIt.Desktop.Views;

public partial class CategoryPickerWindow : Window
{
    private CategoryChoice? _choice;

    public CategoryPickerWindow()
    {
        InitializeComponent();
    }

    private CategoryPickerViewModel Model => (CategoryPickerViewModel)DataContext!;

    /// <summary>Asks for a Twitch category; gives the choice, or null when cancelled.</summary>
    public static async Task<CategoryChoice?> ShowAsync(Window owner, TwitchViewModel twitch, string heading, bool offersFallback)
    {
        var window = new CategoryPickerWindow { DataContext = new CategoryPickerViewModel(twitch, heading, offersFallback) };
        window.Opened += (_, _) => window.QueryBox.Focus();
        await window.ShowDialog(owner);
        return window._choice;
    }

    private void QueryKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key is Key.Enter && Model.SearchCommand.CanExecute(null))
            Model.SearchCommand.Execute(null);
    }

    private void ResultDoubleTapped(object? sender, TappedEventArgs args) => Pick(sender, args);

    private void Pick(object? sender, RoutedEventArgs args)
    {
        if (Model.Selected is not { } category)
            return;

        _choice = new CategoryChoice(category);
        Close();
    }

    private void UseFallback(object? sender, RoutedEventArgs args)
    {
        _choice = new CategoryChoice(null);
        Close();
    }

    private void Cancel(object? sender, RoutedEventArgs args) => Close();
}
