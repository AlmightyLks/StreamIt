using StreamIt.Engine.Sources;

namespace StreamIt.Engine.YouTube;

/// <summary>
/// Plays a channel's or playlist's videos straight from YouTube, storing nothing. Its videos are the
/// videos' page links, which <see cref="Livestream"/> turns into playable links with yt-dlp just
/// before each plays. Each pass reads the link again once it is a while old, so new videos join.
/// </summary>
/// <param name="tabs">For a channel, which of its tabs to play.</param>
/// <param name="time">The clock it reads the link again by; the system's unless a test sets one.</param>
public sealed class YouTubeSource(YtDlp ytDlp, string url, YouTubeTabs tabs = YouTubeTabs.Videos, TimeProvider? time = null)
    : LivestreamSource, IDisposable
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly CancellationTokenSource _stopping = new();
    private Task? _watching;
    private DateTimeOffset _listedAt;

    public string Url { get; } = url;

    public YouTubeTabs Tabs { get; } = tabs;

    /// <summary>What the link held when it was last read; null until then. Can be set to what an earlier run read.</summary>
    public YouTubeListing? Listing { get; set; }

    /// <summary>Whether the link is read again by itself; when off, only <see cref="RefreshAsync"/> does.</summary>
    public bool AutoUpdate { get; set; } = true;

    /// <summary>Raised, on a background thread, when watching finds the link's videos changed.</summary>
    public event Action? Changed;

    /// <summary>Reads the link again.</summary>
    /// <exception cref="InvalidOperationException">yt-dlp could not read the link.</exception>
    public async Task<YouTubeListing> RefreshAsync(CancellationToken cancellationToken = default)
    {
        var listing = await ytDlp.ListAsync(Url, Tabs, cancellationToken);
        Listing = listing;
        _listedAt = _time.GetUtcNow();
        return listing;
    }

    /// <summary>Every video's link, excluded ones too, in play order; read when not read yet.</summary>
    public async Task<IReadOnlyList<string>> GetVideosAsync(CancellationToken cancellationToken = default) =>
        [.. (Listing ?? await RefreshAsync(cancellationToken)).Videos.Select(video => video.Url)];

    /// <summary>Looks at the link again every <see cref="YouTubeDownloader.RefreshEvery"/>, raising <see cref="Changed"/> when its videos changed. Does nothing while <see cref="AutoUpdate"/> is off.</summary>
    public void StartWatching() => _watching ??= Task.Run(async () =>
    {
        while (!_stopping.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(YouTubeDownloader.RefreshEvery, _time, _stopping.Token);
                if (!AutoUpdate)
                    continue;

                var before = Listing?.Videos.Select(video => video.Id).ToList() ?? [];
                var after = await RefreshAsync(_stopping.Token);
                if (!before.SequenceEqual(after.Videos.Select(video => video.Id)))
                    Changed?.Invoke();
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (InvalidOperationException)
            {
                // YouTube didn't answer this time; the next look tries again.
            }
        }
    });

    protected override async Task<string?> NextAsync(string? previous, CancellationToken cancellationToken)
    {
        // A new pass reads the link again once the last reading is old, unless it is being watched.
        if (Listing is null || (previous is null && AutoUpdate && _watching is null && _time.GetUtcNow() - _listedAt > YouTubeDownloader.RefreshEvery))
        {
            try
            {
                await RefreshAsync(cancellationToken);
            }
            catch (InvalidOperationException) when (Listing is not null)
            {
                // Keep playing what was there.
            }
        }

        var videos = Listing!.Videos;
        if (previous is null)
            return videos.FirstOrDefault()?.Url;

        var index = videos.ToList().FindIndex(video => video.Url == previous);
        return index >= 0 && index + 1 < videos.Count ? videos[index + 1].Url : index < 0 ? videos.FirstOrDefault()?.Url : null;
    }

    // Only cancelled, not disposed: the background loop may still be reading the token.
    public void Dispose() => _stopping.Cancel();
}
