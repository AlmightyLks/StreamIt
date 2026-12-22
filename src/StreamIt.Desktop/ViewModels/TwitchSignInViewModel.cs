using CommunityToolkit.Mvvm.ComponentModel;

namespace StreamIt.Desktop.ViewModels;

/// <summary>The code to enter on Twitch while signing in, and what went wrong if it did.</summary>
public partial class TwitchSignInViewModel : ViewModelBase
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCode), nameof(IsWaiting))]
    private string? _code;

    [ObservableProperty]
    private Uri? _address;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWaiting))]
    private string? _problem;

    public bool HasCode => Code is not null;

    /// <summary>Whether Twitch is still being asked for a code.</summary>
    public bool IsWaiting => Code is null && Problem is null;
}
