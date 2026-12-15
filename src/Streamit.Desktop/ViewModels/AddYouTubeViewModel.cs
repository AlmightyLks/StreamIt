using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Streamit.Desktop.Services;
using Streamit.Engine.YouTube;

namespace Streamit.Desktop.ViewModels;

/// <summary>
/// Adding a YouTube channel or playlist: its link is looked up, what it holds is shown, and the user
/// picks whether to download its videos or stream them, with streaming suggested for big ones.
/// </summary>
public partial class AddYouTubeViewModel(Func<YtDlp?> findYtDlp) : ViewModelBase
{
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LookUpCommand))]
    private string _url = "";

    /// <summary>Everything the link holds, every tab of a channel included, once looked up.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChannel))]
    [NotifyPropertyChangedFor(nameof(VideosLabel))]
    [NotifyPropertyChangedFor(nameof(ShortsLabel))]
    [NotifyPropertyChangedFor(nameof(StreamsLabel))]
    private YouTubeListing? _everything;

    /// <summary>Whether the link is a channel, whose tabs are picked.</summary>
    public bool IsChannel => Everything?.IsChannel is true;

    [ObservableProperty]
    private bool _includeVideos = true;

    [ObservableProperty]
    private bool _includeShorts;

    [ObservableProperty]
    private bool _includeStreams;

    partial void OnIncludeVideosChanged(bool value) => ShowChosenTabs();
    partial void OnIncludeShortsChanged(bool value) => ShowChosenTabs();
    partial void OnIncludeStreamsChanged(bool value) => ShowChosenTabs();

    /// <summary>The channel tabs ticked.</summary>
    public YouTubeTabs Tabs =>
        (IncludeVideos ? YouTubeTabs.Videos : 0) | (IncludeShorts ? YouTubeTabs.Shorts : 0) | (IncludeStreams ? YouTubeTabs.Streams : 0);

    public string VideosLabel => Label("Videos", YouTubeTabs.Videos);
    public string ShortsLabel => Label("Shorts", YouTubeTabs.Shorts);
    public string StreamsLabel => Label("Past livestreams", YouTubeTabs.Streams);

    private string Label(string name, YouTubeTabs tab) => Everything is { } listing ? $"{name} ({listing.Count(tab):N0})" : name;

    /// <summary>Narrows what is shown to the ticked tabs, and suggests how to play that.</summary>
    private void ShowChosenTabs()
    {
        if (Everything is not { } everything)
            return;

        Listing = everything.Only(everything.IsChannel ? Tabs : YouTubeTabs.All);
        Mode = StreamRecommended ? YouTubeMode.Stream : YouTubeMode.Download;
    }

    /// <summary>What the link holds on the ticked tabs: what is added.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasListing))]
    [NotifyPropertyChangedFor(nameof(ListingSummary))]
    [NotifyPropertyChangedFor(nameof(Advice))]
    [NotifyPropertyChangedFor(nameof(StreamRecommended))]
    [NotifyPropertyChangedFor(nameof(DownloadRecommended))]
    [NotifyPropertyChangedFor(nameof(DownloadSize))]
    [NotifyPropertyChangedFor(nameof(CanAdd))]
    private YouTubeListing? _listing;

    /// <summary>Whether there is something to add: a looked-up link with videos on the ticked tabs.</summary>
    public bool CanAdd => Listing is { Videos.Count: > 0 };

    /// <summary>Why the link couldn't be looked up.</summary>
    [ObservableProperty]
    private string? _problem;

    /// <summary>Whether yt-dlp is missing, so it has to be located first.</summary>
    [ObservableProperty]
    private bool _needsYtDlp;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Downloading))]
    [NotifyPropertyChangedFor(nameof(Streaming))]
    private YouTubeMode _mode = YouTubeMode.Download;

    public bool HasListing => Listing is not null;

    public bool Downloading
    {
        get => Mode is YouTubeMode.Download;
        set
        {
            if (value)
                Mode = YouTubeMode.Download;
        }
    }

    public bool Streaming
    {
        get => Mode is YouTubeMode.Stream;
        set
        {
            if (value)
                Mode = YouTubeMode.Stream;
        }
    }

    /// <summary>Free room where downloads go, which a big channel may not fit in.</summary>
    private static long? FreeBytes()
    {
        try
        {
            Directory.CreateDirectory(DiskUsage.YouTubeFolder);
            return new DriveInfo(DiskUsage.YouTubeFolder).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Why streaming is suggested; null when downloading is fine.</summary>
    public string? Advice => Listing is { Videos.Count: > 0 } listing ? listing.StreamingAdvice(FreeBytes()) : null;

    public bool StreamRecommended => Advice is not null;

    public bool DownloadRecommended => CanAdd && Advice is null;

    /// <summary>Like "Lofi Girl · 312 videos · 104 h".</summary>
    public string ListingSummary => Listing is not { } listing ? "" :
        $"{listing.Title} · {(listing.Videos.Count is 1 ? "1 video" : $"{listing.Videos.Count} videos")} · {Hours(listing.TotalLength)}";

    /// <summary>What downloading every video takes, for the download choice.</summary>
    public string DownloadSize => Listing is { } listing ? $"About {DiskUsage.Format(listing.EstimatedDownloadBytes)} on disk, kept until the source is removed." : "";

    private static string Hours(TimeSpan length) => length.TotalHours >= 1 ? $"{length.TotalHours:0.#} h" : $"{length.TotalMinutes:0} min";

    private bool CanLookUp() => Uri.TryCreate(Url.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    /// <summary>Reads what the link holds and suggests how to play it.</summary>
    [RelayCommand(CanExecute = nameof(CanLookUp))]
    private async Task LookUpAsync(CancellationToken cancellationToken)
    {
        Problem = null;
        Listing = null;
        Everything = null;
        if (findYtDlp() is not { } ytDlp)
        {
            NeedsYtDlp = true;
            return;
        }

        NeedsYtDlp = false;
        try
        {
            // Every tab of a channel is read, so each can show how many videos it has.
            var listing = await Task.Run(() => ytDlp.ListAsync(Url, YouTubeTabs.All, cancellationToken), cancellationToken);
            if (listing.Videos.Count is 0)
            {
                Problem = "There are no videos at that link.";
                return;
            }

            Everything = listing;
            ShowChosenTabs();
        }
        catch (InvalidOperationException e)
        {
            Problem = e.Message;
        }
    }
}
