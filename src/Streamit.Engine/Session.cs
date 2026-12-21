using System.Globalization;

namespace Streamit.Engine;

/// <summary>
/// Where a stream should pick up, after a restart or from an earlier run: a video and how far into it.
/// </summary>
public sealed record ResumePoint(string Video, TimeSpan Position);

/// <summary>
/// One run of the sender: how far its stream has got, and where in the stream each video was placed,
/// so a restart can tell which video was on air and how far into it.
/// </summary>
/// <param name="start">Where to start, or null for the first video.</param>
/// <param name="readRate">How fast the sender sends, as a multiple of real time.</param>
/// <param name="time">The clock; only tests give another.</param>
internal sealed class Session(ResumePoint? start, double readRate = 1, TimeProvider? time = null)
{
    /// <summary>The figures are measured over this long: short enough to follow the stream, long enough not to jump about.</summary>
    private static readonly TimeSpan FiguresOver = TimeSpan.FromSeconds(3);

    /// <summary>Whether the videos arrive too slowly is judged over this long.</summary>
    private static readonly TimeSpan SlowOver = TimeSpan.FromSeconds(5);

    /// <summary>Nothing sent for this long counts as a halt. The sender reports four times a second.</summary>
    private static readonly TimeSpan HaltedAfter = TimeSpan.FromSeconds(1.5);

    /// <summary>Where the sender had got to at one of its reports, and how long feeding had waited for it by then.</summary>
    private readonly record struct Report(long At, long StreamMicroseconds, long Bytes, long Frames, TimeSpan Waited);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly List<Report> _reports = [];
    private long _bytes;
    private long _frames;
    private TimeSpan _waited;
    private long? _waitingSince;

    private readonly Lock _lock = new();
    private readonly List<(string Video, TimeSpan Offset, TimeSpan Seek)> _played = [];
    private long _streamTimeMicroseconds = -1;
    private long _lastProgress = (time ?? TimeProvider.System).GetTimestamp();
    private int? _droppedFrames;

    /// <summary>Called with the video when a different one comes on air, from the thread reading the progress.</summary>
    public Action<string>? OnAirChanged { get; set; }

    private string? _lastOnAir;

    /// <summary>Where this session started, or null for the first video.</summary>
    public ResumePoint? Start => start;

    /// <summary>How long ago the stream time last moved forward, or since the session began.</summary>
    public TimeSpan SinceProgress => _time.GetElapsedTime(Volatile.Read(ref _lastProgress));

    private volatile bool _preparing = true;

    /// <summary>Whether the next video is being got ready, so nothing new is fed in for now.</summary>
    public bool IsPreparing => _preparing;

    /// <summary>Records that a video is fed in whole, and the next is being got ready.</summary>
    public void Preparing() => _preparing = true;

    /// <summary>Records that a video was fed in at this stream time, starting this far into the file.</summary>
    public void Played(string video, TimeSpan offset, TimeSpan seek)
    {
        // The wait for it is over; from here on the stream has to move again.
        if (_preparing)
            Volatile.Write(ref _lastProgress, _time.GetTimestamp());
        _preparing = false;

        lock (_lock)
            _played.Add((video, offset, seek));
    }

    /// <summary>Reads one line of ffmpeg's progress output.</summary>
    public void OnProgress(string line)
    {
        var equals = line.IndexOf('=');
        if (equals <= 0)
            return;

        var value = line[(equals + 1)..];
        switch (line[..equals])
        {
            // The stream time moving forward, which the watchdog watches.
            case "out_time_us" when long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var microseconds)
                && microseconds > Volatile.Read(ref _streamTimeMicroseconds):
                Volatile.Write(ref _streamTimeMicroseconds, microseconds);
                Volatile.Write(ref _lastProgress, _time.GetTimestamp());
                break;

            // What the sender has put out so far. Its own "bitrate" and "fps" are averages since it
            // started, which hardly move after a while, so the figures are worked out from these.
            case "total_size" when long.TryParse(value, CultureInfo.InvariantCulture, out var bytes):
                lock (_lock)
                    _bytes = bytes;
                break;
            case "frame" when long.TryParse(value, CultureInfo.InvariantCulture, out var frames):
                lock (_lock)
                    _frames = frames;
                break;
            case "drop_frames" when int.TryParse(value, out var droppedFrames):
                lock (_lock)
                    _droppedFrames = droppedFrames;
                break;

            // The last line of each report.
            case "progress":
                lock (_lock)
                    AddReport();
                if (OnAirChanged is { } onAirChanged && OnAir?.Video is { } video && video != _lastOnAir)
                {
                    _lastOnAir = video;
                    onAirChanged(video);
                }
                break;
        }
    }

    /// <summary>Records that feeding hands the sender data, which it takes once it has room for it.</summary>
    public void Waiting()
    {
        lock (_lock)
            _waitingSince = _time.GetTimestamp();
    }

    /// <summary>Records that the sender took the data.</summary>
    public void Taken()
    {
        lock (_lock)
        {
            _waited = WaitedSoFar();
            _waitingSince = null;
        }
    }

    /// <summary>
    /// The frame rate and bitrate the sender is putting out right now, and how many frames it has
    /// dropped so far. The rates fall to zero when it stops sending.
    /// </summary>
    public (double? FrameRate, double? BitrateKbps, int? DroppedFrames) LatestProgress
    {
        get
        {
            lock (_lock)
                return Over(FiguresOver) is var (from, to, seconds) && seconds >= 0.5
                    ? ((to.Frames - from.Frames) / seconds, (to.Bytes - from.Bytes) * 8 / 1000.0 / seconds, _droppedFrames)
                    : (null, null, _droppedFrames);
        }
    }

    /// <summary>
    /// Whether the videos arrive slower than they are sent: the stream falls behind the clock while the
    /// sender has room for more. When feeding has to wait for the sender instead, it is the sending that is slow.
    /// </summary>
    public bool IsStarved
    {
        get
        {
            lock (_lock)
                return Over(SlowOver) is var (from, to, seconds)
                    && seconds >= SlowOver.TotalSeconds * 0.9
                    && (to.StreamMicroseconds - from.StreamMicroseconds) / 1e6 < seconds * readRate * 0.9
                    && (to.Waited - from.Waited).TotalSeconds < seconds / 2;
        }
    }

    /// <summary>What the stream is doing right now.</summary>
    public StreamState State =>
        Volatile.Read(ref _streamTimeMicroseconds) < 0 ? StreamState.Connecting
        : SinceProgress < HaltedAfter ? StreamState.Live
        : IsStarved || _preparing ? StreamState.WaitingForVideo
        : StreamState.Halted;

    private TimeSpan WaitedSoFar() => _waited + (_waitingSince is { } since ? _time.GetElapsedTime(since) : TimeSpan.Zero);

    private Report Now() => new(_time.GetTimestamp(), Volatile.Read(ref _streamTimeMicroseconds), _bytes, _frames, WaitedSoFar());

    private void AddReport()
    {
        // Until something goes out there is nothing to measure.
        if (Volatile.Read(ref _streamTimeMicroseconds) < 0)
            return;

        _reports.Add(Now());

        // One report from before the longest stretch measured is kept, to measure from.
        while (_reports.Count > 2 && _time.GetElapsedTime(_reports[1].At) >= SlowOver)
            _reports.RemoveAt(0);
    }

    /// <summary>
    /// The last stretch of about this length. It ends at the latest report, or right now when the
    /// sender has gone quiet: it reports nothing while it sends nothing.
    /// </summary>
    private (Report From, Report To, double Seconds)? Over(TimeSpan length)
    {
        if (_reports is [])
            return null;

        var to = _time.GetElapsedTime(_reports[^1].At) < TimeSpan.FromSeconds(1) ? _reports[^1] : Now();
        var from = _reports.FindLastIndex(report => _time.GetElapsedTime(report.At, to.At) >= length) is >= 0 and var index ? _reports[index] : _reports[0];
        return (from, to, _time.GetElapsedTime(from.At, to.At).TotalSeconds);
    }

    /// <summary>
    /// The video on air right now and how far into it; null before the first video goes out.
    /// </summary>
    public (string Video, TimeSpan Position)? OnAir
    {
        get
        {
            var microseconds = Volatile.Read(ref _streamTimeMicroseconds);
            if (microseconds < 0)
                return null;

            var streamTime = TimeSpan.FromMicroseconds(microseconds);
            lock (_lock)
                return _played.FindLast(played => played.Offset <= streamTime) is { } onAir
                    ? (onAir.Video, streamTime - onAir.Offset + onAir.Seek)
                    : null;
        }
    }

    /// <summary>
    /// The video on air when the stream stopped, and how far into it; where this session started
    /// when nothing went out.
    /// </summary>
    public ResumePoint? GetResumePoint()
    {
        var microseconds = Volatile.Read(ref _streamTimeMicroseconds);
        if (microseconds < 0)
            return start;

        var streamTime = TimeSpan.FromMicroseconds(microseconds);
        lock (_lock)
        {
            if (_played.FindLast(played => played.Offset <= streamTime) is not { Video: not null } onAir)
                return start;

            return new ResumePoint(onAir.Video, streamTime - onAir.Offset + onAir.Seek);
        }
    }
}
