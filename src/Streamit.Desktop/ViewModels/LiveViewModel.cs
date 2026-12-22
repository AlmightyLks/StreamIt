using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Streamit.Desktop.Services;
using Streamit.Engine;
using Streamit.Engine.Twitch;
using Streamit.Engine.Sources;

namespace Streamit.Desktop.ViewModels;

/// <summary>
/// The stream while it is live: what is on air and up next, how the connection is doing, the
/// preview image, and the playlist, which can still be edited.
/// </summary>
public partial class LiveViewModel : ViewModelBase
{
    private static readonly TimeSpan GrabEvery = TimeSpan.FromSeconds(2);

    private const int BitrateHistoryLength = 60;

    private Livestream? _livestream;
    private Playlist? _playlist;
    private readonly DispatcherTimer _timer;
    private readonly List<double> _bitrateSamples = [];
    private DateTime _startedAt;
    private string? _grabbedVideo;
    private TimeSpan _grabbedPosition;
    private bool _grabbing;
    private string? _measuredVideo;
    private TimeSpan? _duration;
    private int _ticks;
    private string? _markedVideo;
    private DateTime _downloadWasSlowAt;

    /// <summary>The slow download warning stays this long after the last sign of it, so it doesn't flicker.</summary>
    private static readonly TimeSpan WarnFor = TimeSpan.FromSeconds(10);

    /// <summary>The status and what is on air are refreshed this often, as often as the stream reports; the numbers once a second.</summary>
    private static readonly TimeSpan TickEvery = TimeSpan.FromMilliseconds(250);
    private const int TicksPerSecond = 4;

    public LiveViewModel()
    {
        _timer = new DispatcherTimer { Interval = TickEvery };
        _timer.Tick += (_, _) => Update();
    }

    /// <summary>The queue's own video for a path the stream plays, which may be a converted copy.</summary>
    public Func<string, string> OriginalOf { get; set; } = path => path;

    /// <summary>The setup view's model, for showing the queue when not streaming.</summary>
    public SetupViewModel? Setup { get; set; }

    /// <summary>Whether a stream is running; the live view shows the queue when not.</summary>
    public bool IsStreaming => _livestream is not null;

    /// <summary>The user asked to stop the stream.</summary>
    public event EventHandler? StopRequested;

    /// <summary>The user took a video out of the queue; its source should leave it out from now on.</summary>
    public event EventHandler<string>? ExcludeRequested;

    [ObservableProperty]
    private string _destinationName = "";

    /// <summary>Whether to remind about marking the stream as a rerun on Twitch.</summary>
    [ObservableProperty]
    private bool _isTwitch;

    [ObservableProperty]
    private string _health = "Starting";

    /// <summary>Whether a video streamed from YouTube arrives slower than it is sent.</summary>
    [ObservableProperty]
    private bool _isDownloadSlow;

    /// <summary>How long the stream has been running, in hours and minutes.</summary>
    [ObservableProperty]
    private string _uptime = "0:00:00";

    /// <summary>The bitrate of the last minute, for the sparkline.</summary>
    [ObservableProperty]
    private IReadOnlyList<double> _bitrateHistory = [];

    [ObservableProperty]
    private string? _nowPlaying;

    [ObservableProperty]
    private string _position = "";

    /// <summary>How far the video on air has got, from 0 to 1.</summary>
    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private string? _nextUp;

    [ObservableProperty]
    private Bitmap? _preview;

    [ObservableProperty]
    private string _bitrate = "—";

    [ObservableProperty]
    private string _frameRate = "—";

    [ObservableProperty]
    private string _droppedFrames = "—";

    [ObservableProperty]
    private string _resolution = "—";

    [ObservableProperty]
    private string _cpu = "—";

    [ObservableProperty]
    private string _ram = "—";

    /// <summary>Keeps the Twitch title and category following the video on air; null when nothing follows it.</summary>
    public TwitchChannelUpdater? Twitch { get; set; }

    /// <summary>The Twitch title and category last set, as "title · category".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTwitchChannel))]
    private string? _twitchChannel;

    public bool HasTwitchChannel => TwitchChannel is not null;

    /// <summary>Why the Twitch title or category isn't following the video, when it isn't.</summary>
    [ObservableProperty]
    private string? _twitchProblem;

    /// <summary>The queue as it is now, with the video on air and the next one marked.</summary>
    public ObservableCollection<VideoItemViewModel> Queue { get; } = [];

    /// <summary>Whether a preview frame has been grabbed yet.</summary>
    public bool HasPreview => Preview is not null;

    partial void OnPreviewChanged(Bitmap? value) => OnPropertyChanged(nameof(HasPreview));

    /// <summary>Takes over an already-running stream.</summary>
    public void Attach(Livestream livestream, Playlist playlist, string destinationName, bool isTwitch)
    {
        _livestream = livestream;
        _playlist = playlist;
        DestinationName = destinationName;
        IsTwitch = isTwitch;
        Health = "Starting";
        Uptime = "0:00:00";
        _bitrateSamples.Clear();
        BitrateHistory = [];
        _startedAt = DateTime.Now;
        _ticks = 0;
        _downloadWasSlowAt = default;
        RefreshQueue();
        _timer.Start();
        OnPropertyChanged(nameof(IsStreaming));
    }

    /// <summary>Forgets the stream, which the caller has stopped.</summary>
    public void Detach()
    {
        _timer.Stop();
        _livestream = null;
        Twitch = null;
        TwitchChannel = null;
        TwitchProblem = null;
        _playlist = null;
        Preview = null;
        NowPlaying = null;
        NextUp = null;
        Position = "";
        Progress = 0;
        IsDownloadSlow = false;
        _measuredVideo = null;
        _grabbedVideo = null;
        _duration = null;
        _bitrateSamples.Clear();
        BitrateHistory = [];
        RefreshQueue();
        OnPropertyChanged(nameof(IsStreaming));
    }

    [RelayCommand]
    private void Skip() => _livestream?.Skip();

    [RelayCommand]
    private void Stop() => StopRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void Shuffle()
    {
        _playlist?.Shuffle();
        RefreshQueue();
    }

    /// <summary>
    /// Takes a video out of the queue and excludes it from its source, so later runs leave it out
    /// too. The one on air keeps playing.
    /// </summary>
    [RelayCommand]
    private void Remove(VideoItemViewModel video)
    {
        if (video.IsOnAir)
            return;

        RemoveFromQueue(video.Path);
        ExcludeRequested?.Invoke(this, video.Path);
    }

    /// <summary>Takes a video out of the queue, when it is in it.</summary>
    public void RemoveFromQueue(string path)
    {
        if (_playlist?.Remove(path) is true)
            RefreshQueue();
    }

    /// <summary>Adds a video to the end of the queue while live.</summary>
    public void Add(string path)
    {
        _playlist?.Add(path);
        RefreshQueue();
    }

    /// <summary>Puts a video in the place of the one at <paramref name="index"/>, as drag and drop asks.</summary>
    public void MoveTo(string path, int index)
    {
        if (_playlist is not { } playlist)
            return;

        var queue = playlist.Videos;
        var current = -1;
        for (var i = 0; i < queue.Count; i++)
            if (queue[i] == path)
            {
                current = i;
                break;
            }

        // Takes the place of the row it is dropped on: after it when dragged down, before it when dragged up.
        if (current < 0 || index < 0 || current == index)
            return;

        // The queue shows the playlist as it is, so it moves the same row; the others stay as they are.
        playlist.Move(path, index);
        Queue.Move(current, index);
        for (var i = Math.Min(current, index); i <= Math.Max(current, index); i++)
            Queue[i].Number = i + 1;
        MarkOnAirAndNext(_livestream?.NowPlaying?.Video);
    }

    /// <summary>Whether anything is queued, which the empty-state hint follows.</summary>
    public bool HasQueue => Queue.Count > 0;

    /// <summary>Refreshes the queue from the playlist, keeping what's on air and next marked.</summary>
    public void RefreshQueue()
    {
        var onAir = _livestream?.NowPlaying?.Video;
        var next = _playlist is { } playlist ? playlist.GetNextVideoAsync(onAir).GetAwaiter().GetResult() : null;

        // Rows already shown are kept, with their thumbnails; new ones load theirs in the background.
        var shown = Queue.GroupBy(item => item.Path).ToDictionary(group => group.Key, group => group.First());
        Queue.Clear();
        foreach (var video in _playlist?.Videos ?? [])
        {
            if (!shown.Remove(video, out var item))
            {
                item = new VideoItemViewModel(video);
                _ = item.LoadThumbnailAsync(CancellationToken.None);
            }

            item.IsOnAir = video == onAir;
            item.IsNext = video == next && onAir is not null;
            item.Number = Queue.Count + 1;
            Queue.Add(item);
        }

        NextUp = NameOfNext(onAir, next);
        OnPropertyChanged(nameof(HasQueue));
    }

    /// <summary>Four times a second: the status, what is on air and how far in. Once a second also the numbers.</summary>
    private void Update()
    {
        if (_livestream is not { } livestream)
            return;

        var everySecond = _ticks++ % TicksPerSecond == 0;
        if (everySecond)
        {
            _ = UpdateNumbersAsync(livestream);
            UpdateTwitch();
        }

        try
        {
            UpdateStatus(livestream);
            UpdateOnAir(livestream.NowPlaying, everySecond);
        }
        catch (Exception)
        {
            // One missed update, such as a history that could not be saved, is not worth stopping over.
        }
    }

    private void UpdateTwitch()
    {
        var last = Twitch?.Last;
        string[] parts = [.. new[] { last?.Title, last?.Category?.Name }.OfType<string>()];
        TwitchChannel = parts.Length > 0 ? string.Join(" · ", parts) : null;
        TwitchProblem = last?.Problem;
    }

    private void UpdateStatus(Livestream livestream)
    {
        Health = livestream.State switch
        {
            StreamState.Live => "Good",
            StreamState.WaitingForVideo => "Waiting for video",
            StreamState.Halted => "No data",
            StreamState.Reconnecting => "Reconnecting",
            StreamState.Stopped => "Stopped",
            _ => "Connecting",
        };

        if (livestream.IsDownloadTooSlow)
            _downloadWasSlowAt = DateTime.Now;
        IsDownloadSlow = DateTime.Now - _downloadWasSlowAt < WarnFor;
        Uptime = FormatTime(DateTime.Now - _startedAt);
    }

    private async Task UpdateNumbersAsync(Livestream livestream)
    {
        // Measuring CPU and RAM looks through every process, so it stays off the window's thread.
        var stats = await Task.Run(livestream.GetStatistics);
        if (livestream != _livestream)
            return;

        Bitrate = stats.BitrateKbps is { } bitrate ? $"{bitrate:0} kbit/s" : "—";
        FrameRate = stats.FrameRate is { } fps ? $"{fps:0.#} fps" : "—";
        DroppedFrames = stats.DroppedFrames is { } dropped ? $"{dropped}" : "—";
        Resolution = stats.Resolution is { } size ? size.ToString() : "—";
        Cpu = stats.CpuPercent is { } cpu ? $"{cpu:0.#} %" : "—";
        Ram = stats.RamBytes is { } ram ? FormatBytes(ram) : "—";

        // The last minute of bitrate, for the sparkline: nothing before the stream first gets going,
        // and zero while it is down.
        if (stats.BitrateKbps is null && _bitrateSamples.Count is 0)
            return;

        _bitrateSamples.Add(stats.BitrateKbps ?? 0);
        while (_bitrateSamples.Count > BitrateHistoryLength)
            _bitrateSamples.RemoveAt(0);
        BitrateHistory = [.. _bitrateSamples];
    }

    private void UpdateOnAir((string Video, TimeSpan Position)? onAir, bool everySecond)
    {
        if (onAir?.Video != _markedVideo || everySecond)
        {
            _markedVideo = onAir?.Video;
            MarkOnAirAndNext(_markedVideo);
        }

        if (onAir is not var (video, position))
        {
            NowPlaying = null;
            Position = "";
            Progress = 0;
            return;
        }

        if (video != _measuredVideo)
        {
            _measuredVideo = video;
            _duration = VideoNames.DurationOf(video);
            if (_duration is null)
                _ = MeasureAsync(video);
        }

        PlayHistory.Record(OriginalOf(video), position);
        NowPlaying = VideoNames.Of(video);
        // While the next video is waited for, the stream's clock can run a little past the end.
        if (_duration is { } end && position > end)
            position = end;
        Position = _duration is { } length ? $"{FormatTime(position)} / {FormatTime(length)}" : FormatTime(position);
        Progress = _duration is { TotalSeconds: > 0 } total ? Math.Clamp(position / total, 0, 1) : 0;

        if (!_grabbing && (video != _grabbedVideo || (position - _grabbedPosition).Duration() >= GrabEvery && !Engine.YouTube.YtDlp.IsWebAddress(video)))
        {
            _grabbedVideo = video;
            _grabbedPosition = position;
            _ = ShowPreviewAsync(video, position);
        }
    }

    /// <summary>Finds out how long a file on air is.</summary>
    private async Task MeasureAsync(string video)
    {
        try
        {
            var length = await Livestream.GetDurationAsync(video, CancellationToken.None);
            if (video == _measuredVideo)
                _duration = length;
        }
        catch (Exception)
        {
            // The position is shown without a length.
        }
    }

    /// <summary>
    /// Shows the frame on air. A video streamed from YouTube has no file to take one from, so its
    /// own picture is shown instead.
    /// </summary>
    private async Task ShowPreviewAsync(string video, TimeSpan position)
    {
        _grabbing = true;
        try
        {
            var picture = !Engine.YouTube.YtDlp.IsWebAddress(video) ? await PreviewGrabber.GrabAsync(video, position, width: 480, CancellationToken.None)
                : await Thumbnails.GetFileAsync(video, CancellationToken.None) is { } file ? new Bitmap(file)
                : null;

            // Another video may have come on air meanwhile.
            if (video == _livestream?.NowPlaying?.Video && (picture is not null || Engine.YouTube.YtDlp.IsWebAddress(video)))
                Preview = picture;
        }
        catch (Exception)
        {
            // One missed picture is not worth stopping over; the next one tries again.
        }
        finally
        {
            _grabbing = false;
        }
    }

    private string? NameOfNext(string? onAir, string? next) =>
        onAir is null || (next ?? _playlist?.Videos.FirstOrDefault()) is not { } upNext ? null : VideoNames.Of(upNext);

    private void MarkOnAirAndNext(string? onAir)
    {
        var next = _playlist is { } playlist ? playlist.GetNextVideoAsync(onAir).GetAwaiter().GetResult() : null;
        NextUp = NameOfNext(onAir, next);
        foreach (var item in Queue)
        {
            item.IsOnAir = item.Path == onAir;
            item.IsNext = item.Path == next && onAir is not null;
        }
    }

    /// <summary>A length of time as 1:02:03, or 2:03 under an hour, with days in front past one: 1 d 02:03:04.</summary>
    internal static string FormatTime(TimeSpan time) => time switch
    {
        { Days: > 0 } => $@"{time.Days} d {time:hh\:mm\:ss}",
        { Hours: > 0 } => time.ToString(@"h\:mm\:ss"),
        _ => time.ToString(@"m\:ss"),
    };

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1 << 30 => $"{bytes / (double)(1 << 30):0.#} GB",
        >= 1 << 20 => $"{bytes / (double)(1 << 20):0.#} MB",
        _ => $"{bytes / (double)(1 << 10):0.#} kB",
    };
}
