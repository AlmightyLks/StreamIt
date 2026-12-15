using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Streamit.Desktop.Services;
using Streamit.Engine.Sources;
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

    /// <summary>Whether its videos are in the playlist.</summary>
    [ObservableProperty]
    private bool _isEnabled;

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

    /// <summary>Lists its videos again; a folder that is gone, or a link that can't be read, has none.</summary>
    public async Task<IReadOnlyList<string>> RefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (Streamed is { } streamed)
            {
                var listing = await Task.Run(() => streamed.RefreshAsync(cancellationToken), cancellationToken);
                VideoNames.Remember(listing);
                Videos = [.. listing.Videos.Select(video => video.Url)];
                _problem = null;
            }
            else
                Videos = await Task.Run(() => Files!.GetVideosAsync(cancellationToken).ToArrayAsync(cancellationToken).AsTask(), cancellationToken);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Videos = [];
        }
        catch (InvalidOperationException e)
        {
            _problem = e.Message;
            Videos = [];
        }

        IsLoading = false;
        UpdateSummary();
        return Videos;
    }

    public void UpdateSummary()
    {
        if (Streamed is not null && _problem is not null)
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
        Summary = string.Join(" · ", parts);

        static string Count(int count) => count is 1 ? "1 video" : $"{count} videos";
    }

    /// <summary>
    /// Starts looking for new videos: a folder is watched, a downloaded source downloads what is
    /// missing, and a streamed one reads its link again now and then. <paramref name="changed"/> is
    /// called, on a background thread, when there may be new videos.
    /// </summary>
    public void StartWatching(Action changed)
    {
        try
        {
            if (Files is { } files)
            {
                files.Changed += changed;
                files.StartWatching();
            }
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
        {
        }

        if (Streamed is { } streamed)
        {
            streamed.Changed += changed;
            streamed.StartWatching();
        }

        if (Downloader is { } downloader)
        {
            // The count of videos still to come changes as each lands; the folder's watch adds them.
            downloader.Listed += _ => Dispatcher.UIThread.Post(UpdateSummary);
            downloader.Downloaded += _ => Dispatcher.UIThread.Post(UpdateSummary);
            downloader.Start();
        }
    }

    public void Dispose()
    {
        Files?.Dispose();
        Streamed?.Dispose();
        Downloader?.Dispose();
    }
}
