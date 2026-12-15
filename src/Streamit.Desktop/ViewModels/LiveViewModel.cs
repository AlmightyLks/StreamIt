using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Streamit.Desktop.Services;
using Streamit.Engine;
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

    /// <summary>What is on air and how far in is refreshed this often; the numbers and preview once a second.</summary>
    private static readonly TimeSpan TickEvery = TimeSpan.FromMilliseconds(250);
    private const int TicksPerSecond = 4;

    public LiveViewModel()
    {
        _timer = new DispatcherTimer { Interval = TickEvery };
        _timer.Tick += async (_, _) => await UpdateAsync();
    }

    /// <summary>The queue's own video for a path the stream plays, which may be a converted copy.</summary>
    public Func<string, string> OriginalOf { get; set; } = path => path;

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
        RefreshQueue();
        _timer.Start();
    }

    /// <summary>Forgets the stream, which the caller has stopped.</summary>
    public void Detach()
    {
        _timer.Stop();
        _livestream = null;
        _playlist = null;
        Preview = null;
        NowPlaying = null;
        NextUp = null;
        Position = "";
        Progress = 0;
        _measuredVideo = null;
        _duration = null;
        _bitrateSamples.Clear();
        BitrateHistory = [];
        RefreshQueue();
    }

    [RelayCommand]
    private async Task Skip()
    {
        _livestream?.Skip();
        // The next video is on air within moments; show it without waiting for the next tick.
        await Task.Delay(100);
        await UpdateAsync(everything: false);
    }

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
            Queue.Add(item);
        }

        OnPropertyChanged(nameof(HasQueue));
    }

    /// <summary>
    /// Four times a second: what is on air and how far in. Once a second also the numbers coming out
    /// and a fresh preview frame.
    /// </summary>
    private async Task UpdateAsync() => await UpdateAsync(everything: _ticks++ % TicksPerSecond == 0);

    private async Task UpdateAsync(bool everything)
    {
        try
        {
            if (_livestream is not { } livestream)
                return;

            if (everything)
                UpdateNumbers(livestream);

            await UpdateOnAirAsync(livestream, everything);
        }
        catch (Exception)
        {
            // One missed update is not worth stopping over; the next tick tries again.
        }
    }

    private void UpdateNumbers(Livestream livestream)
    {
        var stats = livestream.GetStatistics();
        Bitrate = stats.BitrateKbps is { } bitrate ? $"{bitrate:0} kbit/s" : "—";
        FrameRate = stats.FrameRate is { } fps ? $"{fps:0.#} fps" : "—";
        DroppedFrames = stats.DroppedFrames is { } dropped ? $"{dropped}" : "—";
        Resolution = stats.Resolution is { } size ? size.ToString() : "—";
        Cpu = stats.CpuPercent is { } cpu ? $"{cpu:0.#} %" : "—";
        Ram = stats.RamBytes is { } ram ? FormatBytes(ram) : "—";
        Health = stats.BitrateKbps switch
        {
            null => "Connecting",
            0 => "No data",
            _ => "Good",
        };
        Uptime = FormatTime(DateTime.Now - _startedAt);

        // The last minute of bitrate, for the sparkline. Reports of "no numbers yet" are skipped.
        if (stats.BitrateKbps is { } kbps)
        {
            _bitrateSamples.Add(kbps);
            while (_bitrateSamples.Count > BitrateHistoryLength)
                _bitrateSamples.RemoveAt(0);
            BitrateHistory = [.. _bitrateSamples];
        }
    }

    private async Task UpdateOnAirAsync(Livestream livestream, bool everything)
    {
        var onAir = livestream.NowPlaying;
        if (onAir is { } now)
            PlayHistory.Record(OriginalOf(now.Video), now.Position);
        NowPlaying = onAir is { } playing ? VideoNames.Of(playing.Video) : null;
        if (onAir?.Video is { } video && video != _measuredVideo)
        {
            _measuredVideo = video;
            _duration = null;
            _duration = VideoNames.DurationOf(video) ?? await Livestream.GetDurationAsync(video, CancellationToken.None);
        }
        Position = onAir is { } air
            ? _duration is { } length ? $"{FormatTime(air.Position)} / {FormatTime(length)}" : FormatTime(air.Position)
            : "";
        Progress = onAir is { } at && _duration is { TotalSeconds: > 0 } total ? Math.Clamp(at.Position / total, 0, 1) : 0;
        if (everything || onAir?.Video != _markedVideo)
        {
            _markedVideo = onAir?.Video;
            MarkOnAirAndNext(onAir?.Video);
        }

        if (!everything)
            return;

        // A video streamed from YouTube has no file to grab a frame from; its row shows its picture.
        if (onAir is { } current && !Engine.YouTube.YtDlp.IsWebAddress(current.Video)
            && (current.Video != _grabbedVideo || current.Position - _grabbedPosition >= GrabEvery))
        {
            _grabbedVideo = current.Video;
            _grabbedPosition = current.Position;
            await GrabPreviewAsync(current.Video, current.Position);
        }
        else if (onAir is { } streamed && Engine.YouTube.YtDlp.IsWebAddress(streamed.Video) && streamed.Video != _grabbedVideo)
        {
            _grabbedVideo = streamed.Video;
            Preview = await Thumbnails.GetFileAsync(streamed.Video, CancellationToken.None) is { } picture ? new Bitmap(picture) : null;
        }
        else if (onAir is null)
        {
            _grabbedVideo = null;
            _grabbedPosition = TimeSpan.Zero;
        }
    }

    private void MarkOnAirAndNext(string? onAir)
    {
        var next = _playlist is { } playlist ? playlist.GetNextVideoAsync(onAir).GetAwaiter().GetResult() : null;
        NextUp = onAir is null || (next ?? _playlist?.Videos.FirstOrDefault()) is not { } upNext ? null : VideoNames.Of(upNext);
        foreach (var item in Queue)
        {
            item.IsOnAir = item.Path == onAir;
            item.IsNext = item.Path == next && onAir is not null;
        }
    }

    private async Task GrabPreviewAsync(string video, TimeSpan position)
    {
        if (_grabbing)
            return;

        _grabbing = true;
        try
        {
            var frame = await PreviewGrabber.GrabAsync(video, position, width: 480, CancellationToken.None);
            if (frame is not null)
                Preview = frame;
        }
        finally
        {
            _grabbing = false;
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
