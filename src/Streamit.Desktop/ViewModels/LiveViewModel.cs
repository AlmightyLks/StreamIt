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

    public LiveViewModel()
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += async (_, _) => await UpdateAsync();
    }

    /// <summary>The user asked to stop the stream.</summary>
    public event EventHandler? StopRequested;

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

    [ObservableProperty]
    private string _machineLoad = "—";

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
        _bitrateSamples.Clear();
        BitrateHistory = [];
        RefreshQueue();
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

    /// <summary>Takes a video out of the queue; the one on air keeps playing.</summary>
    [RelayCommand]
    private void Remove(VideoItemViewModel video)
    {
        if (_playlist?.Remove(video.Path) is true)
            RefreshQueue();
    }

    /// <summary>Moves a queued video up or down. The one on air stays where it is.</summary>
    [RelayCommand]
    private void MoveUp(VideoItemViewModel video) => Move(video, -1);

    [RelayCommand]
    private void MoveDown(VideoItemViewModel video) => Move(video, 1);

    private void Move(VideoItemViewModel video, int direction)
    {
        if (_playlist is not { } playlist)
            return;

        var queue = playlist.Videos;
        var from = -1;
        for (var i = 0; i < queue.Count; i++)
            if (queue[i] == video.Path)
            {
                from = i;
                break;
            }

        var to = from + direction;
        if (from < 0 || to < 0 || to >= queue.Count)
            return;

        playlist.Move(video.Path, to);
        RefreshQueue();
    }

    /// <summary>Adds a video to the end of the queue while live.</summary>
    public void Add(string path)
    {
        _playlist?.Add(path);
        RefreshQueue();
    }

    /// <summary>Puts a video at a position in the queue, as drag and drop asks.</summary>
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

        // Dropping on itself, or one step down onto its own gap, changes nothing.
        if (current < 0 || current == index || current + 1 == index)
            return;

        playlist.Move(path, index);
        RefreshQueue();
    }

    /// <summary>Whether anything is queued, which the empty-state hint follows.</summary>
    public bool HasQueue => Queue.Count > 0;

    /// <summary>Refreshes the queue from the playlist, keeping what's on air and next marked.</summary>
    public void RefreshQueue()
    {
        var onAir = _livestream?.NowPlaying?.Video;
        var next = _playlist is { } playlist ? playlist.GetNextVideoAsync(onAir).GetAwaiter().GetResult() : null;

        Queue.Clear();
        foreach (var video in _playlist?.Videos ?? [])
        {
            var item = new VideoItemViewModel(video) { IsOnAir = video == onAir, IsNext = video == next && onAir is not null };
            Queue.Add(item);
        }

        OnPropertyChanged(nameof(HasQueue));
    }

    /// <summary>Once a second: the numbers coming out, what is on air, and a fresh preview frame.</summary>
    private async Task UpdateAsync()
    {
        try
        {
            if (_livestream is not { } livestream)
                return;

            var stats = livestream.GetStatistics();
            Bitrate = stats.BitrateKbps is { } bitrate ? $"{bitrate:0} kbit/s" : "—";
            FrameRate = stats.FrameRate is { } fps ? $"{fps:0.#} fps" : "—";
            DroppedFrames = stats.DroppedFrames is { } dropped ? $"{dropped}" : "—";
            Resolution = stats.Resolution is { } size ? size.ToString() : "—";
            Cpu = stats.CpuPercent is { } cpu ? $"{cpu:0.#} %" : "—";
            Ram = stats.RamBytes is { } ram ? FormatBytes(ram) : "—";
            MachineLoad = stats.Load is { } load ? $"{load:0.00}" : "—";
            Health = stats.BitrateKbps switch
            {
                null => "Connecting",
                0 => "No data",
                _ => "Good",
            };
            Uptime = (DateTime.Now - _startedAt).ToString(@"hh\:mm\:ss");

            // The last minute of bitrate, for the sparkline. Reports of "no numbers yet" are skipped.
            if (stats.BitrateKbps is { } kbps)
            {
                _bitrateSamples.Add(kbps);
                while (_bitrateSamples.Count > BitrateHistoryLength)
                    _bitrateSamples.RemoveAt(0);
                BitrateHistory = [.. _bitrateSamples];
            }

            var onAir = livestream.NowPlaying;
            NowPlaying = onAir is { } playing ? Path.GetFileName(playing.Video) : null;
            Position = onAir is { } air ? air.Position.ToString(@"hh\:mm\:ss") : "";
            MarkOnAirAndNext(onAir?.Video);

            if (onAir is { } current
                && (current.Video != _grabbedVideo || current.Position - _grabbedPosition >= GrabEvery))
            {
                _grabbedVideo = current.Video;
                _grabbedPosition = current.Position;
                await GrabPreviewAsync(current.Video, current.Position);
            }
            else if (onAir is null)
            {
                _grabbedVideo = null;
                _grabbedPosition = TimeSpan.Zero;
            }
        }
        catch (Exception)
        {
            // One missed update is not worth stopping over; the next tick tries again.
        }
    }

    private void MarkOnAirAndNext(string? onAir)
    {
        var next = _playlist is { } playlist ? playlist.GetNextVideoAsync(onAir).GetAwaiter().GetResult() : null;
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

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1 << 30 => $"{bytes / (double)(1 << 30):0.#} GB",
        >= 1 << 20 => $"{bytes / (double)(1 << 20):0.#} MB",
        _ => $"{bytes / (double)(1 << 10):0.#} kB",
    };
}
