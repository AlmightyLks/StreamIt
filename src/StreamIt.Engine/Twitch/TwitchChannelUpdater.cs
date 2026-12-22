namespace StreamIt.Engine.Twitch;

/// <summary>
/// Changes the Twitch channel's title and category as each video comes on air. It works in the
/// background and never holds up the stream: whatever Twitch does, the stream goes on.
/// </summary>
/// <param name="describe">The name, source and, when asked, YouTube game of a video, by the path or link the stream plays. It may look the game up; it should not throw.</param>
/// <param name="signInHint">Said after "Not signed in to Twitch.", such as how to sign in where this runs.</param>
/// <param name="time">The clock; only tests give another.</param>
public sealed class TwitchChannelUpdater : IAsyncDisposable
{
    /// <summary>The problem shown while there is no sign-in Twitch accepts.</summary>
    public const string NotSignedIn = "Not signed in to Twitch.";

    /// <summary>How long to wait before each new try when Twitch can't be reached.</summary>
    private static readonly TimeSpan[] RetryAfter = [TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60)];

    private readonly TwitchAuth _auth;
    private readonly TwitchClient _client;
    private readonly Func<string, bool, CancellationToken, Task<VideoInfo>> _describe;
    private readonly string _notSignedIn;
    private readonly Action<LogEntry> _log;
    private readonly TimeProvider _time;
    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _disposed = new();

    /// <summary>Twitch's category for each name asked about so far, games included; null where Twitch has none.</summary>
    private readonly Dictionary<string, TwitchCategory?> _byName = new(StringComparer.OrdinalIgnoreCase);

    private TwitchSettings _settings;
    private string? _onAir;
    private CancellationTokenSource? _updating;
    private Task _work = Task.CompletedTask;

    // What Twitch was last told, so only what differs is sent. Only the one running update touches these.
    private string? _sentTitle;
    private TwitchCategory? _sentCategory;

    public TwitchChannelUpdater(TwitchAuth auth, TwitchClient client, TwitchSettings settings, Func<string, bool, CancellationToken, Task<VideoInfo>> describe,
        Action<LogEntry> log, TimeProvider? time = null, string? signInHint = null)
    {
        _notSignedIn = signInHint is null ? NotSignedIn : $"{NotSignedIn} {signInHint}";
        _auth = auth;
        _client = client;
        _settings = settings;
        _describe = describe;
        _log = log;
        _time = time ?? TimeProvider.System;
        _auth.SignedInChanged += OnSignedInChanged;
    }

    /// <summary>What was last set on Twitch, and the last problem, if any.</summary>
    public TwitchUpdate Last { get; private set; } = new(null, null, null);

    /// <summary>A video came on air: brings Twitch up to date for it, in the background.</summary>
    public void OnAir(string video)
    {
        lock (_lock)
        {
            _onAir = video;
            Update();
        }
    }

    /// <summary>The settings changed while live: brings Twitch up to date for the video on air.</summary>
    public void SettingsChanged(TwitchSettings settings)
    {
        lock (_lock)
        {
            _settings = settings;
            Update();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _auth.SignedInChanged -= OnSignedInChanged;
        await _disposed.CancelAsync();
        await _work;
        _updating?.Dispose();
        _disposed.Dispose();
    }

    // Signed in again, maybe after the sign-in was refused: catch up with the video on air.
    private void OnSignedInChanged()
    {
        if (_auth.Current is not null)
            lock (_lock)
                Update();
    }

    /// <summary>Stops the update under way and starts one for the video on air, once the old one has let go.</summary>
    private void Update()
    {
        if (_onAir is not { } video || _disposed.IsCancellationRequested)
            return;

        var oldUpdating = _updating;
        oldUpdating?.Cancel();
        _updating = CancellationTokenSource.CreateLinkedTokenSource(_disposed.Token);
        var (previous, settings, ct) = (_work, _settings, _updating.Token);
        _work = Task.Run(async () =>
        {
            await previous;
            oldUpdating?.Dispose(); // The previous update has let go; release its token registrations.
            await UpdateAsync(video, settings, ct);
        });
    }

    private async Task UpdateAsync(string video, TwitchSettings settings, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await SendAsync(video, settings, ct);
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (TwitchException e) when (e.Failure is TwitchFailure.Unreachable && attempt < RetryAfter.Length)
            {
                try
                {
                    await Task.Delay(RetryAfter[attempt], _time, ct);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
            catch (TwitchException e) when (e.Failure is TwitchFailure.SignInInvalid)
            {
                // Nothing more to try until there's a sign-in again, which OnSignedInChanged hears about.
                Fail(_notSignedIn);
                return;
            }
            catch (TwitchException e)
            {
                Fail(e.Message);
                return;
            }
            catch (Exception e)
            {
                Fail($"Twitch: {e.Message}");
                return;
            }
        }
    }

    private async Task SendAsync(string video, TwitchSettings settings, CancellationToken ct)
    {
        var withGame = settings is { Categories: not null, UseYouTubeGames: true };
        var info = await _describe(video, withGame, ct);
        var title = settings.TitleTemplate is { } template ? TwitchTitle.Render(template, info.Name, info.SourceName, info.CreationDate) : null;
        var category = settings.Categories?.For(info, withGame && info.YouTubeGame is { } game ? await FindAsync(game, ct) : null);

        // A category without an ID wasn't found when it was picked; one Twitch still doesn't have is left
        // alone, as sending its empty ID would clear the channel's category.
        if (category is { Id.Length: 0 })
            category = await FindAsync(category.Name, ct);

        var newTitle = title is not null && title != _sentTitle ? title : null;
        var newCategory = category is not null && category.Id != _sentCategory?.Id ? category : null;
        if (newTitle is not null || newCategory is not null)
        {
            await _auth.CallAsync(async signIn =>
            {
                await _client.SetChannelAsync(signIn.AccessToken, signIn.UserId, newTitle, newCategory?.Id, ct);
                return true;
            }, ct);

            _sentTitle = title ?? _sentTitle;
            _sentCategory = category ?? _sentCategory;
            _log(new LogEntry(LogSeverity.Information, "Twitch: title set to {Title}, category {Category}",
                _sentTitle ?? "(unchanged)", _sentCategory?.Name ?? "(unchanged)"));
        }

        Last = new TwitchUpdate(_sentTitle, _sentCategory, null);
    }

    /// <summary>Twitch's category by its name, asked once per name; null when Twitch has none by that name.</summary>
    private async Task<TwitchCategory?> FindAsync(string name, CancellationToken ct)
    {
        lock (_byName)
            if (_byName.TryGetValue(name, out var known))
                return known;

        var found = await _auth.CallAsync(signIn => _client.FindCategoryAsync(signIn.AccessToken, name, ct), ct);
        lock (_byName)
            _byName[name] = found;
        return found;
    }

    private void Fail(string problem)
    {
        // Said once per problem, so a Twitch outage over many videos doesn't fill the log.
        if (Last.Problem != problem)
            _log(new LogEntry(LogSeverity.Warning, "{Problem}", problem));
        Last = Last with { Problem = problem };
    }
}
