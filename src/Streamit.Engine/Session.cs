using System.Diagnostics;
using System.Globalization;

namespace Streamit.Engine;

/// <summary>
/// Where a stream should pick up after a restart: a video and how far into it.
/// </summary>
internal sealed record ResumePoint(string Video, TimeSpan Position);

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
        const string key = "out_time_us=";
        if (!line.StartsWith(key, StringComparison.Ordinal)
            || !long.TryParse(line.AsSpan(key.Length), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var microseconds)
            || microseconds <= Volatile.Read(ref _streamTimeMicroseconds))
            return;

        Volatile.Write(ref _streamTimeMicroseconds, microseconds);
        Volatile.Write(ref _lastProgress, Stopwatch.GetTimestamp());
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
