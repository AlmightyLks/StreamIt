using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Streamit.Desktop.Services;
using Streamit.Engine.Twitch;

namespace Streamit.Desktop.ViewModels;

/// <summary>
/// Twitch's part of the setup: the sign-in, whether the title and category follow each video, the
/// title template, and the categories for videos nothing else gives one or that have their own.
/// </summary>
public partial class TwitchViewModel : ViewModelBase
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };

    public TwitchViewModel(Keychain keychain)
    {
        if (TwitchClientId.Current is not { } clientId)
            return;

        Client = new TwitchClient(_http, clientId);
        Auth = new TwitchAuth(Client, new TwitchKeychainStore(keychain));
        Auth.SignedInChanged += () => Dispatcher.UIThread.Post(ShowSignIn);
        _ = LoadSignInAsync();
    }

    /// <summary>Talks to Twitch; null when there is no client ID, so Twitch can't be used.</summary>
    public TwitchClient? Client { get; }

    /// <summary>The sign-in; null when there is no client ID.</summary>
    public TwitchAuth? Auth { get; }

    public bool HasClientId => Auth is not null;

    public string NoClientId => $"{TwitchClientId.Missing} The title and category can't follow the videos.";

    /// <summary>Who is signed in, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSignedIn), nameof(SignedInText), nameof(Problem))]
    private string? _signedInAs;

    public bool IsSignedIn => SignedInAs is not null;

    public string SignedInText => SignedInAs is { } name ? $"Signed in as {name}" : "Not signed in";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUsed), nameof(Problem))]
    private bool _changeTitle;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUsed), nameof(Problem))]
    private bool _changeCategory;

    [ObservableProperty]
    private string _titleTemplate = "{video}";

    /// <summary>Whether a YouTube video takes the game YouTube lists for it, ahead of its source's category.</summary>
    [ObservableProperty]
    private bool _useYouTubeGames = true;

    /// <summary>The category for videos nothing else gives one; Always On until another is picked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FallbackName))]
    private TwitchCategory? _fallback;

    public string FallbackName => Fallback?.Name ?? TwitchConfig.AlwaysOn;

    /// <summary>Videos with a category of their own, by path or link; a null category gives the fallback on purpose.</summary>
    public Dictionary<string, TwitchCategory?> VideoCategories { get; } = new(StringComparer.Ordinal);

    /// <summary>Whether anything on the channel follows the videos.</summary>
    public bool IsUsed => ChangeTitle || ChangeCategory;

    /// <summary>Why the options won't take effect, shown beside them; going live works either way.</summary>
    public string? Problem => IsUsed && !IsSignedIn && HasClientId
        ? "Sign in to Twitch for these to take effect. Going live works without it."
        : null;

    /// <summary>What follows the videos changed; a live stream catches up, and the settings are saved.</summary>
    public event EventHandler? Changed;

    partial void OnChangeTitleChanged(bool value) => Changed?.Invoke(this, EventArgs.Empty);
    partial void OnChangeCategoryChanged(bool value) => Changed?.Invoke(this, EventArgs.Empty);
    partial void OnTitleTemplateChanged(string value) => Changed?.Invoke(this, EventArgs.Empty);
    partial void OnUseYouTubeGamesChanged(bool value) => Changed?.Invoke(this, EventArgs.Empty);
    partial void OnFallbackChanged(TwitchCategory? value) => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>Says the categories changed, after a source's or a video's was set.</summary>
    public void CategoriesChanged() => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>Signs in with a code shown through <paramref name="show"/>, then makes sure there is a fallback.</summary>
    /// <exception cref="TwitchException">The code expired, or Twitch couldn't be reached.</exception>
    public async Task SignInAsync(Action<DeviceCode> show, CancellationToken ct)
    {
        await Auth!.SignInAsync(show, ct);
        if (Fallback is null)
        {
            try
            {
                Fallback = await Auth.CallAsync(signIn => Client!.FindCategoryAsync(signIn.AccessToken, TwitchConfig.AlwaysOn, ct), ct);
            }
            catch (TwitchException)
            {
                // Left without an ID, the channel updater looks Always On up by its name.
            }
        }
    }

    [RelayCommand]
    private async Task SignOutAsync()
    {
        if (Auth is not null)
            await Auth.SignOutAsync(CancellationToken.None);
    }

    /// <summary>Categories whose names are like the query, best first.</summary>
    /// <exception cref="TwitchException">Signed out, or Twitch couldn't be reached.</exception>
    public Task<IReadOnlyList<TwitchCategory>> SearchAsync(string query, CancellationToken ct) =>
        Auth is null
            ? Task.FromResult<IReadOnlyList<TwitchCategory>>([])
            : Auth.CallAsync(signIn => Client!.SearchCategoriesAsync(signIn.AccessToken, query, 10, ct), ct);

    /// <summary>What the channel updater works from, with each source's category.</summary>
    public TwitchSettings Settings(IEnumerable<SourceViewModel> sources) => new(
        ChangeTitle ? TitleTemplate : null,
        ChangeCategory
            ? new TwitchCategories(
                Fallback ?? new TwitchCategory("", TwitchConfig.AlwaysOn), // Without an ID the category is left as it is
                sources.Where(source => source.TwitchCategory is not null).ToDictionary(source => source.Key, source => source.TwitchCategory!),
                new Dictionary<string, TwitchCategory?>(VideoCategories))
            : null,
        UseYouTubeGames);

    public void Apply(AppSettings settings)
    {
        TitleTemplate = settings.TwitchTitle ?? TitleTemplate;
        ChangeTitle = settings.TwitchChangeTitle ?? false;
        ChangeCategory = settings.TwitchChangeCategory ?? false;
        UseYouTubeGames = settings.TwitchYouTubeGames ?? true;
        Fallback = settings.TwitchFallback;
        foreach (var (video, category) in settings.TwitchVideoCategories ?? [])
            VideoCategories[video] = category;
    }

    public AppSettings Capture(AppSettings settings) => settings with
    {
        TwitchTitle = TitleTemplate,
        TwitchChangeTitle = ChangeTitle,
        TwitchChangeCategory = ChangeCategory,
        TwitchYouTubeGames = UseYouTubeGames,
        TwitchFallback = Fallback,
        TwitchVideoCategories = VideoCategories.Count > 0 ? new(VideoCategories) : null,
    };

    private async Task LoadSignInAsync()
    {
        try
        {
            await Auth!.GetAsync(CancellationToken.None);
        }
        catch (TwitchException)
        {
            // Couldn't be renewed now; it is tried again when the channel is next changed.
        }
        ShowSignIn();
    }

    private void ShowSignIn() => SignedInAs = Auth?.Current?.DisplayName;
}
