using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using StreamIt.Desktop.ViewModels;
using StreamIt.Engine.Twitch;

namespace StreamIt.Desktop.Views;

public partial class TwitchSignInWindow : Window
{
    private readonly CancellationTokenSource _cancel = new();

    public TwitchSignInWindow()
    {
        InitializeComponent();
    }

    private TwitchSignInViewModel Model => (TwitchSignInViewModel)DataContext!;

    /// <summary>Shows the code to enter on Twitch until it is entered, the code expires, or the window is closed.</summary>
    public static async Task ShowAsync(Window owner, TwitchViewModel twitch)
    {
        var window = new TwitchSignInWindow { DataContext = new TwitchSignInViewModel() };
        window.Opened += async (_, _) => await window.SignInAsync(twitch);
        window.Closed += (_, _) => window._cancel.Cancel();
        await window.ShowDialog(owner);
    }

    private async Task SignInAsync(TwitchViewModel twitch)
    {
        try
        {
            await twitch.SignInAsync(code => Dispatcher.UIThread.Post(() =>
            {
                Model.Code = code.UserCode;
                Model.Address = code.VerificationUri;
            }), _cancel.Token);
            Close();
        }
        catch (OperationCanceledException)
        {
            // Closed before the code was entered.
        }
        catch (TwitchException exception)
        {
            Model.Code = null;
            Model.Problem = exception.Message;
        }
    }

    private async void CopyCode(object? sender, RoutedEventArgs args)
    {
        if (Clipboard is { } clipboard && Model.Code is { } code)
            await clipboard.SetTextAsync(code);
    }

    private async void OpenTwitch(object? sender, RoutedEventArgs args)
    {
        if (Model.Address is { } address)
            await Launcher.LaunchUriAsync(address);
    }

    private void Cancel(object? sender, RoutedEventArgs args) => Close();
}
