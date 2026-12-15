using Avalonia.Controls;
using Avalonia.Input;
using Streamit.Desktop.Views;

namespace Streamit.Desktop;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    /// <summary>Asks before going on, in a small themed dialog.</summary>
    public Task<bool> ConfirmAsync(string message) => ConfirmWindow.ShowAsync(this, message);
}
