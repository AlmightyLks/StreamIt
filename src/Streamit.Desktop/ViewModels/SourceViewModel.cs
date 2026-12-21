using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Streamit.Desktop.Services;
using Streamit.Engine.Sources;
using Streamit.Engine.Twitch;
using Streamit.Engine.YouTube;

namespace Streamit.Desktop.ViewModels;

/// <summary>
/// Where the playlist's videos come from: a folder, or a YouTube channel or playlist, downloaded or
/// streamed. It can be ticked off without losing it, and it remembers the videos left out of it.
/// Saved between runs.
/// </summary>
public partial class SourceViewModel : ViewModelBase, IDisposable
{
    /// <summary>A folder of videos.</summary>
    public SourceViewModel(string folder, bool isEnabled = true, IEnumerable<string>? excluded = null)
    {
        Files = new FolderSource(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)));
        Source = Files;
        Key = Files.Path;
        Name = Path.GetFileName(Files.Path) is { Length: > 0 } name ? name : Files.Path;
        Exclude(excluded);
        _isEnabled = isEnabled;
    }

    /// <summary>A YouTube channel or playlist, downloaded into <paramref name="downloadRoot"/> or streamed.</summary>
    public SourceViewModel(string url, YouTubeMode mode, string title, YtDlp ytDlp, string downloadRoot,
        bool isEnabled = true, IEnumerable<string>? excluded = null, YouTubeTabs tabs = YouTubeTabs.Videos)
    {
        YouTubeUrl = url;
        Mode = mode;
        Tabs = tabs;
        Key = url;
        Name = title;
        if (mode is YouTubeMode.Stream)
        {
            Streamed = new YouTubeSource(ytDlp, url, tabs);
            Source = Streamed;
        }
        else
        {
            var folder = YouTubeDownloader.FolderFor(downloadRoot, url);
            Directory.CreateDirectory(folder);
            Downloader = new YouTubeDownloader(ytDlp, url, folder, tabs);
            Files = new FolderSource(folder);
            Source = Files;
        }

        Exclude(excluded);
        _isEnabled = isEnabled;
    }

    private void Exclude(IEnumerable<string>? excluded)
    {
        foreach (var video in excluded ?? [])
            Source.Exclude(video);
    }

    /// <summary>The engine's view of the source, which holds the exclusions.</summary>
    public LivestreamSource Source { get; }

    /// <summary>The folder the videos are files in: the folder itself, or where YouTube videos are downloaded to; null when streamed.</summary>
    public FolderSource? Files { get; }

    /// <summary>Fills <see cref="Files"/> from YouTube, for a downloaded source.</summary>
    public YouTubeDownloader? Downloader { get; }

    /// <summary>The YouTube source itself, for a streamed one.</summary>
    public YouTubeSource? Streamed { get; }

    /// <summary>What tells sources apart: the folder, or the YouTube link.</summary>
    public string Key { get; }

    /// <summary>The folder the videos are files in; null when streamed.</summary>
    public string? Folder => Files?.Path;

    public string? YouTubeUrl { get; }

    public YouTubeMode? Mode { get; }

    /// <summary>For a YouTube channel, which of its tabs it plays.</summary>
    public YouTubeTabs Tabs { get; } = YouTubeTabs.Videos;

    public bool IsYouTube => YouTubeUrl is not null;

    /// <summary>Whether its videos play straight from YouTube.</summary>
    public bool IsStreamed => Streamed is not null;

    /// <summary>The folder's own name, or the channel's or playlist's title.</summary>
    public string Name { get; }

    /// <summary>Where it comes from, for its tooltip.</summary>
    public string Where => Mode switch
    {
        YouTubeMode.Stream => $"{YouTubeUrl}\nStreamed straight from YouTube",
        YouTubeMode.Download => $"{YouTubeUrl}\nDownloaded into {Folder}",
        _ => Key,
    };

    /// <summary>What updating by itself means for this source, for the checkbox's tooltip.</summary>
    public string AutoUpdateTip => IsYouTube
        ? "Look for new videos on startup and every 30 minutes"
        : "Look for new videos on startup and whenever the folder changes";

    /// <summary>Whether its videos are in the playlist.</summary>
    [ObservableProperty]
    private bool _isEnabled;

    /// <summary>The Twitch category its videos get; null for the fallback.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TwitchCategoryText))]
    private TwitchCategory? _twitchCategory;

    public string TwitchCategoryText => TwitchCategory?.Name ?? "Fallback category";

    /// <summary>Every video it has, excluded ones too, as last listed.</summary>
    public IReadOnlyList<string> Videos { get; private set; } = [];

    /// <summary>How many videos it has and how many are left out, or what is wrong with it.</summary>
    [ObservableProperty]
    private string _summary = "Reading…";

    /// <summary>Whether its videos are being listed for the first time; a YouTube link takes a while.</summary>
    [ObservableProperty]
    private bool _isLoading = true;

    /// <summary>Why YouTube couldn't be read, last time it was tried.</summary>
    private string? _problem;

    /// <summary>
    /// Whether it keeps itself up to date: read on startup, then a folder is watched and a YouTube
    /// link read again every half hour. When off, it changes only when updated by hand.
    /// </summary>
    [ObservableProperty]
    private bool _autoUpdate = true;

    partial void OnAutoUpdateChanged(bool value)
    {
        Streamed?.AutoUpdate = value;
        Downloader?.AutoUpdate = value;
        if (_changed is not null)
            WatchFolder();
    }

    /// <summary>Whether it is being read right now.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUpdate))]
    private bool _isUpdating;

    public bool CanUpdate => !IsUpdating;

    /// <summary>Takes up what it held in an earlier run; false when it hasn't been read before.</summary>
    public async Task<bool> LoadCachedAsync()
    {
        if (await Task.Run(() => SourceCache.Load(Key)) is not { } cached)
            return false;

        if (cached.Listing is { } listing)
        {
            VideoNames.Remember(listing);
            Streamed?.Listing = listing;
            Downloader?.Listing = listing;
        }

        Videos = cached.Videos;
        IsLoading = false;
        UpdateSummary();
        return true;
    }

    /// <summary>
    /// Lists its videos again. A folder is always looked through; a YouTube link is read when
    /// <paramref name="readLink"/> says so or it never was, else its last reading is used. A folder
    /// that is gone has no videos; a link that can't be read keeps the ones it had.
    /// </summary>
    public async Task<IReadOnlyList<string>> RefreshAsync(bool readLink, CancellationToken cancellationToken = default)
    {
        IsUpdating = true;
        try
        {
            if (Streamed is { } streamed)
            {
                var listing = readLink || streamed.Listing is null
                    ? await Task.Run(() => streamed.RefreshAsync(cancellationToken), cancellationToken)
                    : streamed.Listing;
                VideoNames.Remember(listing);
                Videos = [.. listing.Videos.Select(video => video.Url)];
            }
            else
            {
                if (readLink && Downloader is { } downloader)
                    await Task.Run(() => downloader.RefreshAsync(cancellationToken), cancellationToken);
                Videos = await Task.Run(() => Files!.GetVideosAsync(cancellationToken).ToArrayAsync(cancellationToken).AsTask(), cancellationToken);
            }

            if (readLink || Streamed is not null)
                _problem = null;
            SaveCache();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Videos = [];
        }
        catch (InvalidOperationException e)
        {
            _problem = e.Message;
        }
        finally
        {
            IsUpdating = false;
            IsLoading = false;
        }

        UpdateSummary();
        return Videos;
    }

    private bool _disposed;

    private void SaveCache()
    {
        var cached = new CachedSource([.. Videos], Streamed?.Listing ?? Downloader?.Listing);
        _ = Task.Run(() =>
        {
            if (!_disposed)
                SourceCache.Save(Key, cached);
        });
    }

    public void UpdateSummary()
    {
        if (_problem is not null && Videos.Count is 0)
        {
            Summary = "Can't read YouTube";
            return;
        }

        if (Streamed is null && !Directory.Exists(Folder))
        {
            Summary = "Folder not found";
            return;
        }

        var excluded = Videos.Count(Source.Excluded.Contains);
        var parts = new List<string> { Count(Videos.Count) };
        if (Downloader is { Listing: not null, Missing: > 0 } downloader)
            parts.Add($"{downloader.Missing} downloading");
        if (excluded > 0)
            parts.Add($"{excluded} excluded");
        if (IsStreamed)
            parts.Add("streamed");
        if (_problem is not null)
            parts.Add("can't read YouTube");
        Summary = string.Join(" · ", parts);

        static string Count(int count) => count is 1 ? "1 video" : $"{count} videos";
    }

    private Action? _changed;

    /// <summary>
    /// Starts looking for new videos, as far as <see cref="AutoUpdate"/> allows. A downloaded source also
    /// downloads what is missing. <paramref name="changed"/> is called, on a background thread, when
    /// there may be new videos.
    /// </summary>
    public void StartWatching(Action changed)
    {
        _changed = changed;
        Files?.Changed += changed;
        WatchFolder();

        if (Streamed is { } streamed)
        {
            streamed.Changed += changed;
            streamed.StartWatching();
        }

        if (Downloader is { } downloader)
        {
            // The count of videos still to come changes as each lands; the folder's watch adds them.
            downloader.Listed += _ => Dispatcher.UIThread.Post(() =>
            {
                _problem = null;
                UpdateSummary();
                SaveCache();
            });
            downloader.MissingChanged += () => Dispatcher.UIThread.Post(UpdateSummary);
            downloader.Start();
        }
    }

    /// <summary>
    /// Watches the folder while it updates by itself, or stops. The folder YouTube videos are
    /// downloaded into is always watched, so each joins as it lands.
    /// </summary>
    private void WatchFolder()
    {
        if (Files is not { } files)
            return;

        try
        {
            if (AutoUpdate || Downloader is not null)
                files.StartWatching();
            else
                files.Dispose(); // Stops the watch; it can be started again
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
        {
        }
    }

    public void Dispose()
    {
        _disposed = true;
        Files?.Dispose();
        Streamed?.Dispose();
        Downloader?.Dispose();
    }
}
