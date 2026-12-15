using System.Diagnostics;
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
internal sealed class Session(ResumePoint? start)
{
    private readonly Lock _lock = new();
    private readonly List<(string Video, TimeSpan Offset, TimeSpan Seek)> _played = [];
    private long _streamTimeMicroseconds = -1;
    private long _lastProgress = Stopwatch.GetTimestamp();
    private double? _frameRate;
    private double? _bitrateKbps;
    private int? _droppedFrames;

    /// <summary>Where this session started, or null for the first video.</summary>
    public ResumePoint? Start => start;

    /// <summary>How long ago the stream time last moved forward, or since the session began.</summary>
    public TimeSpan SinceProgress => Stopwatch.GetElapsedTime(Volatile.Read(ref _lastProgress));

    /// <summary>Records that a video was fed in at this stream time, starting this far into the file.</summary>
    public void Played(string video, TimeSpan offset, TimeSpan seek)
    {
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
                Volatile.Write(ref _lastProgress, Stopwatch.GetTimestamp());
                break;

            // What the sender is actually putting out, for the statistics.
            case "fps" when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var frameRate):
                lock (_lock)
                    _frameRate = frameRate;
                break;
            case "bitrate" when value.EndsWith("kbits/s", StringComparison.Ordinal)
                && double.TryParse(value[..^"kbits/s".Length], NumberStyles.Float, CultureInfo.InvariantCulture, out var bitrateKbps):
                lock (_lock)
                    _bitrateKbps = bitrateKbps;
                break;
            case "drop_frames" when int.TryParse(value, out var droppedFrames):
                lock (_lock)
                    _droppedFrames = droppedFrames;
                break;
        }
    }

    /// <summary>
    /// The latest progress report: the frame rate and bitrate the sender is putting out, and how
    /// many frames it has dropped so far.
    /// </summary>
    public (double? FrameRate, double? BitrateKbps, int? DroppedFrames) LatestProgress
    {
        get
        {
            lock (_lock)
                return (_frameRate, _bitrateKbps, _droppedFrames);
        }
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
