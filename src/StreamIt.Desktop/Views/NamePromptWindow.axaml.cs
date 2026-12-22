using Avalonia.Controls;
using Avalonia.Interactivity;

namespace StreamIt.Desktop.Views;

public partial class NamePromptWindow : Window
{
    private string? _answer;

    public NamePromptWindow()
    {
        InitializeComponent();
    }

    /// <summary>Asks for a name; the text entered, or null when cancelled.</summary>
    public static async Task<string?> ShowAsync(Window owner, string question, string? current = null)
    {
        var window = new NamePromptWindow
        {
            QuestionText = { Text = question },
            NameBox = { Text = current },
        };
        await window.ShowDialog(owner);
        return window._answer;
    }

    private void Ok(object? sender, RoutedEventArgs e)
    {
        _answer = NameBox.Text?.Trim();
        Close();
    }

    private void Cancel(object? sender, RoutedEventArgs e) => Close();
}
