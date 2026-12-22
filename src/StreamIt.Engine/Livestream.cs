using System.Diagnostics;
using System.Globalization;
using System.Text;
using CliWrap;
using CliWrap.Buffered;
using NetMQ;
using NetMQ.Sockets;
using StreamIt.Engine.Destinations;
using StreamIt.Engine.Sources;
using StreamIt.Engine.YouTube;

namespace StreamIt.Engine;

public class Livestream
{
    public required LivestreamSource Source { get; set; }
    public required LivestreamDestination Destination { get; set; }
    public required LivestreamSettings Settings { get; set; }
    public Action<LogEntry>? Log { get; set; }

    /// <summary>
    /// Plays videos that are YouTube links, as a streamed <see cref="YouTubeSource"/> gives them.
    /// Without it, such videos are skipped.
    /// </summary>
    public YtDlp? YtDlp { get; set; }

    /// <summary>Videos whose format was already checked and warned about, so each is warned about once.</summary>
    private readonly HashSet<string> formatChecked = [];

    /// <summary>The size of the first video actually played, which the stream takes when videos are sent unchanged.</summary>
    private VideoSize? firstVideoSize;

    /// <summary>The session on air, whose progress the statistics read; null while none is running.</summary>
    private volatile Session? currentSession;

    /// <summary>The video being fed, or got ready for it.</summary>
    private volatile string? feeding;

    private volatile bool running;

    /// <summary>Whether the stream failed and nothing has gone out since.</summary>
    private volatile bool restarting;

    /// <summary>The video being fed, which a skip ends early; null between videos.</summary>
    private volatile CancellationTokenSource? skipping;

    /// <summary>Whether a settings change asked for the sender to restart; the session CTS is cancelled.</summary>
    private volatile bool restartRequested;

    /// <summary>The CTS of the current sender session, so a settings change can cancel it.</summary>
    private volatile CancellationTokenSource? currentSessionCts;

    /// <summary>
    /// How fast to send, as a multiple of real time. Only tests change it, to run quicker.
    /// </summary>
    internal double ReadRate { get; init; } = 1;

    /// <summary>Wait before restarting a failed stream. Fixed, not exponential.</summary>
    internal TimeSpan FirstRetryDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>A stream whose time doesn't move forward for this long counts as stalled and is restarted.</summary>
    internal TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// How long one sender session may run before it is restarted on purpose, resuming where it left off.
    /// Null (the default) means no planned restart. Twitch ends streams at 48 hours, so a platform
    /// with such a limit sets this slightly below it.
    /// </summary>
    public TimeSpan? PlannedRestartAfter { get; set; }

    /// <summary>
    /// Streams the source's videos to the destination, looping until cancelled.
    /// One sender ffmpeg stays connected; each video is fed into it in turn. When the sender fails or stalls,
    /// it is restarted after a growing wait, resuming the video that was playing where it stopped.
    /// </summary>
    public Task StartAsync(CancellationToken cancellationToken = default) => StartAsync(resume: null, cancellationToken);

    /// <summary>
    /// Like <see cref="StartAsync(CancellationToken)"/>, but starts at the given video and how far into it;
    /// from the first video when that video is no longer in the source.
    /// </summary>
    public async Task StartAsync(ResumePoint? resume, CancellationToken cancellationToken)
    {
        running = true;
        lastOnAir = null; // A new start announces its first video, even one that was on air when the last run ended
        restarting = false;
        try
        {
            await KeepStreamingAsync(resume, cancellationToken);
        }
        finally
        {
            running = false;
        }
    }

    private async Task KeepStreamingAsync(ResumePoint? resume, CancellationToken cancellationToken)
    {
        while (true)
        {
            var session = new Session(resume, ReadRate) { OnAirChanged = RaiseOnAirChanged };

            if (await RunSessionAsync(session, cancellationToken) is not { } failure)
                return;

            // A settings change asked for a restart: go again at once, without counting a failure.
            if (failure == RestartRequestedSentinel)
            {
                restarting = false;
                resume = session.GetResumePoint();
                continue;
            }

            // The planned restart time was reached (Twitch's 48-hour limit): restart at once, resuming.
            if (failure == PlannedRestartSentinel)
            {
                restarting = false;
                resume = session.GetResumePoint();
                Info("Planned restart after {Elapsed:0.###} h, resuming {Video} at {Position:hh\\:mm\\:ss\\.ff}.",
                    PlannedRestartAfter?.TotalHours ?? 0, resume?.Video ?? "?", resume?.Position ?? TimeSpan.Zero);
                continue;
            }

            restarting = true;
            resume = session.GetResumePoint();

            var delay = FirstRetryDelay;
            if (resume is null)
                Warn("{Failure}. Restarting in {Delay:0.###} s.", failure, delay.TotalSeconds);
            else
                Warn("{Failure}. Restarting in {Delay:0.###} s, resuming {Video} at {Position:hh\\:mm\\:ss\\.ff}.",
                    failure, delay.TotalSeconds, resume.Video, resume.Position);

            await Task.Delay(delay, cancellationToken);
        }
    }

    /// <summary>
    /// How long getting the next video ready may take before it counts as a stall. Longer than
    /// <see cref="StallTimeout"/>: a restart would only begin the same lookup again.
    /// </summary>
    private static readonly TimeSpan PrepareTimeout = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Runs one sender until it fails or stalls, and says why; null when there was nothing to play.
    /// </summary>
    private async Task<string?> RunSessionAsync(Session session, CancellationToken cancellationToken)
    {
        currentSession = session;
        _zmqPort += 2; // A fresh port pair per session, so a restarted ffmpeg never inherits a stale connection
        var hasVideos = true;
        var stalled = false;
        var plannedRestart = false;
        var sessionStarted = Stopwatch.GetTimestamp();
        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        currentSessionCts = sessionCts;
        using var watchCts = new CancellationTokenSource();

        // Restarts the sender when the stream time stops moving forward, even if ffmpeg itself never gives up,
        // or when the planned restart time is reached (Twitch ends streams at 48 hours).
        var watching = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    await Task.Delay(StallTimeout / 5, watchCts.Token);
                    if (session.SinceProgress > (session.IsPreparing ? PrepareTimeout : StallTimeout))
                    {
                        stalled = true;
                        await sessionCts.CancelAsync();
                        return;
                    }

                    if (PlannedRestartAfter is { } planned && Stopwatch.GetElapsedTime(sessionStarted) >= planned)
                    {
                        plannedRestart = true;
                        await sessionCts.CancelAsync();
                        return;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, CancellationToken.None);

        try
        {
            var result = await Cli.Wrap("ffmpeg")
                .WithArguments([
                    "-hide_banner",                         // Skip the version banner
                    "-loglevel", "warning",                 // Only log warnings and errors
                    "-progress", "pipe:1",                  // Report how far the stream has got, on standard output
                    "-stats_period", "0.25",                // Four times a second
                    "-readrate", ReadRate.ToString(CultureInfo.InvariantCulture), // Send at real-time speed, on one clock for the whole stream
                    "-f", "mpegts",                         // Input is MPEG-TS
                    "-i", "pipe:0",                         // Read it from standard input, written by the feeders
                    .. GetVideoArguments(),                 // Copy or re-encode the video
                    .. GetAudioArguments(),                 // Copy the sound, or turn it down
                    .. Destination.GetOutputArguments(),    // Where the stream goes
                ])
                .WithStandardInputPipe(PipeSource.Create(async (input, ct) => hasVideos = await FeedAsync(input, session, ct)))
                .WithStandardOutputPipe(PipeTarget.ToDelegate(session.OnProgress))
                .WithStandardErrorPipe(PipeTarget.ToDelegate(line => Warn("Sender: {Line}", line)))
                .WithValidation(CommandResultValidation.None)
                .ExecuteAsync(sessionCts.Token);

            // Without videos the sender gets no input and stops, which is expected.
            if (!hasVideos)
                return null;

            return result.ExitCode == 0
                ? "The sender ffmpeg stopped"
                : $"The sender ffmpeg exited with code {result.ExitCode}";
        }
        catch (OperationCanceledException) when (stalled && !cancellationToken.IsCancellationRequested)
        {
            return $"The stream stalled: nothing was sent for {StallTimeout.TotalSeconds:0.###} s";
        }
        catch (OperationCanceledException) when (plannedRestart && !cancellationToken.IsCancellationRequested)
        {
            return PlannedRestartSentinel;
        }
        catch (OperationCanceledException) when (restartRequested && !cancellationToken.IsCancellationRequested)
        {
            restartRequested = false;
            return RestartRequestedSentinel;
        }
        finally
        {
            currentSession = null;
            currentSessionCts = null;
            restartRequested = false;
            await watchCts.CancelAsync();
            await watching;
        }
    }

    /// <summary>Returned by <see cref="RunSessionAsync"/> when a settings change asked for a restart.</summary>
    private const string RestartRequestedSentinel = "\0restart";

    /// <summary>Returned by <see cref="RunSessionAsync"/> when the planned restart time was reached.</summary>
    private const string PlannedRestartSentinel = "\0planned";

    private void Info(string template, params object?[] values) => Write(LogSeverity.Information, template, values);

    private void Warn(string template, params object?[] values) => Write(LogSeverity.Warning, template, values);

    private void Error(string template, params object?[] values) => Write(LogSeverity.Error, template, values);

    // Every value is redacted, so the stream key can't reach any log.
    private void Write(LogSeverity severity, string template, object?[] values) => Log?.Invoke(new LogEntry(severity, template,
        [.. values.Select(value => value is string text ? Destination.Redact(text) : value)]));

    internal IEnumerable<string> GetVideoArguments() => Settings.VideoBitrateKbps is { } kbps
        ? [
            .. Settings.Encoder.GetGlobalArguments(),   // The GPU device, when the encoder needs one
            .. Settings.Encoder.GetEncodeArguments(kbps), // Re-encode as H.264 at a constant bitrate
            .. Settings.Encoder.GetFilterArguments(Settings.Resolution, Settings.FrameRate, _zmqPort), // Fixed size and frame rate, if set
        ]
        : [
            "-c:v", "copy",                                 // Pass video through unchanged
        ];

    /// <summary>
    /// The time of the last video keyframe at or before <paramref name="position"/>; the start when there is none.
    /// </summary>
    internal static async Task<TimeSpan> GetKeyframeBeforeAsync(string video, TimeSpan position, CancellationToken ct)
    {
        var result = await Cli.Wrap("ffprobe")
            .WithArguments([
                "-v", "error",                                  // Only log errors
                "-select_streams", "v:0",                       // The video
                "-read_intervals", $"{position.TotalSeconds.ToString("F3", CultureInfo.InvariantCulture)}%+#1", // Jump there, which lands on the keyframe before, and read one packet
                "-show_entries", "packet=pts_time",             // Its time
                "-of", "default=noprint_wrappers=1:nokey=1",    // As a bare number
                video,                                          // File to inspect
            ])
            .WithValidation(CommandResultValidation.None)
            .ExecuteBufferedAsync(ct);

        return double.TryParse(result.StandardOutput.Split('\n')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            ? TimeSpan.FromSeconds(seconds)
            : TimeSpan.Zero;
    }

    /// <summary>How long a video is, or null when ffprobe can't tell.</summary>
    public static async Task<TimeSpan?> GetDurationAsync(string video, CancellationToken ct)
    {
        var result = await Cli.Wrap("ffprobe")
            .WithArguments([
                "-v", "error",                                  // Only log errors
                "-show_entries", "format=duration",             // Print just the file's length
                "-of", "default=noprint_wrappers=1:nokey=1",    // As a bare number, no labels
                video,                                          // File to inspect
            ])
            .WithValidation(CommandResultValidation.None)
            .ExecuteBufferedAsync(ct);

        return result.ExitCode == 0 && double.TryParse(result.StandardOutput, CultureInfo.InvariantCulture, out var seconds)
            ? TimeSpan.FromSeconds(seconds)
            : null;
    }

    /// <summary>
    /// For each kind of stream in a video (video, audio, ...), the span its packets cover: from the first
    /// decode time, which can be below zero (B-frames, audio priming), to the end of the last packet,
    /// which can be past the container's length.
    /// </summary>
    internal sealed record Timeline(IReadOnlyDictionary<string, (TimeSpan Start, TimeSpan End)> Streams);

    /// <summary>
    /// A video's own format: its size, and each problem the platforms won't take when it is played unchanged.
    /// </summary>
    internal sealed record VideoFormat(VideoSize Size, IReadOnlyList<string> Problems);

    /// <param name="readWholeUpTo">Videos up to this long are read in full; longer ones only at their start and end.</param>
    internal static async Task<Timeline?> GetTimelineAsync(string video, CancellationToken ct, double readWholeUpTo = 30)
    {
        if (await GetDurationAsync(video, ct) is not { } duration)
            return null;

        // A link's end is taken from its header: YouTube can take longer to send the last seconds than
        // the video before it plays.
        var isLink = YtDlp.IsWebAddress(video);

        // Long videos: only the first 100 packets and the last 10 seconds, so they stay quick to inspect.
        // Two separate calls, because several ranges in one call aren't read on every system.
        var tail = Math.Max(0, duration.TotalSeconds - 10).ToString("F3", CultureInfo.InvariantCulture);
        string[] start = ["-read_intervals", "%+#100"];
        string[][] ranges = isLink ? [start]
            : duration.TotalSeconds <= readWholeUpTo ? [[]]
            : [start, ["-read_intervals", $"{tail}%"]];

        var output = string.Concat(await Task.WhenAll(ranges.Select(range => ProbePacketsAsync(video, range, ct))));

        var kinds = new Dictionary<string, string>();               // Stream index to kind
        var spans = new Dictionary<string, (double Start, double End)>(); // Stream index to span

        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var fields = line.Split('|').Skip(1)
                .Select(field => field.Split('=', 2))
                .Where(pair => pair.Length == 2)
                .ToDictionary(pair => pair[0], pair => pair[1]);

            if (line.StartsWith("stream|") && fields.TryGetValue("index", out var index) && fields.TryGetValue("codec_type", out var kind))
                kinds[index] = kind;
            else if (line.StartsWith("packet|")
                && fields.TryGetValue("stream_index", out var stream)
                && double.TryParse(fields.GetValueOrDefault("dts_time"), CultureInfo.InvariantCulture, out var dts))
            {
                var end = dts + (double.TryParse(fields.GetValueOrDefault("duration_time"), CultureInfo.InvariantCulture, out var length) ? length : 0);
                spans[stream] = spans.TryGetValue(stream, out var span)
                    ? (Math.Min(span.Start, dts), Math.Max(span.End, end))
                    : (dts, end);
            }
        }

        var streams = spans
            .Where(span => kinds.ContainsKey(span.Key))
            .GroupBy(span => kinds[span.Key], span => span.Value)
            .ToDictionary(
                group => group.Key,
                group => (TimeSpan.FromSeconds(group.Min(s => s.Start)), TimeSpan.FromSeconds(group.Max(s => isLink ? Math.Max(s.End, duration.TotalSeconds) : s.End))));

        return streams.Count > 0 ? new Timeline(streams) : null;
    }

    /// <summary>
    /// Lists each packet's stream, decode time and length, and each stream's kind, as ffprobe's compact output.
    /// </summary>
    private static async Task<string> ProbePacketsAsync(string video, string[] range, CancellationToken ct) =>
        await ProbeWithRetryAsync(async () =>
        {
            var result = await Cli.Wrap("ffprobe")
                .WithArguments([
                    "-v", "error",                              // Only log errors
                    .. range,                                   // Which part of the file to read; all of it when empty
                    "-show_entries",
                    "packet=stream_index,dts_time,duration_time:stream=index,codec_type", // Each packet's stream, decode time and length; each stream's kind
                    "-of", "compact",                           // One line per packet or stream, as key=value pairs
                    video,                                      // File to inspect
                ])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);
            return (result.ExitCode, result.StandardOutput);
        });

    /// <summary>
    /// Runs <paramref name="probe"/> until its output is complete or it has been tried three times.
    /// Now and then, seen on Windows, ffprobe stops before it has listed everything. Taken as it is,
    /// that would end the video too early and put the next one on top of it, so it is asked again.
    /// </summary>
    internal static async Task<string> ProbeWithRetryAsync(Func<Task<(int ExitCode, string StandardOutput)>> probe)
    {
        const int attempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            var (exitCode, output) = await probe();

            // The streams come last, so with them there the packets are all there too.
            if (attempt == attempts || exitCode is 0 && output.Contains("packet|") && output.Contains("stream|"))
                return output;
        }
    }

    /// <summary>Longest stretch between keyframes the platforms take on a stream sent unchanged.</summary>
    internal static readonly TimeSpan MaxKeyframeGap = TimeSpan.FromSeconds(4);

    /// <summary>Highest video bitrate Twitch takes on most channels.</summary>
    internal const int TwitchMaxBitrateKbps = 6000;

    /// <summary>
    /// What the platforms won't take about a video sent unchanged: keyframes too far apart, a size that
    /// differs from <paramref name="reference"/>, the stream's first video, or a bitrate over Twitch's cap.
    /// Each problem is one line of a warning; null when the file can't be read or has no video.
    /// </summary>
    internal static async Task<VideoFormat?> GetFormatAsync(string video, VideoSize? reference, CancellationToken ct)
    {
        var info = await ProbeFormatInfoAsync(video, ct);
        if (info is not { } format)
            return null;

        var times = (await ProbeKeyframesAsync(video, ct)).Order().Prepend(TimeSpan.Zero).ToList();
        var gap = times.Zip(times.Skip(1), (earlier, later) => later - earlier)
            .DefaultIfEmpty(TimeSpan.Zero).Max();

        var problems = new List<string>();
        if (gap > MaxKeyframeGap)
            problems.Add($"keyframes can be {gap.TotalSeconds:0.#} s apart; platforms ask for {MaxKeyframeGap.TotalSeconds:0} s or less");
        if (reference is { } size && format.Size != size)
            problems.Add($"its size {format.Size} differs from the first video's {size}, which the stream keeps");
        if (format.BitrateKbps is { } kbps && kbps > TwitchMaxBitrateKbps)
            problems.Add($"its video bitrate is about {kbps:0} kbit/s, over Twitch's cap of {TwitchMaxBitrateKbps}");

        return new VideoFormat(format.Size, problems);
    }

    /// <summary>Reads a video's size and bitrate; its stream's own bitrate when there is one, the file's otherwise.</summary>
    private static async Task<(VideoSize Size, int? BitrateKbps)?> ProbeFormatInfoAsync(string video, CancellationToken ct)
    {
        var result = await Cli.Wrap("ffprobe")
            .WithArguments([
                "-v", "error",                                  // Only log errors
                "-select_streams", "v:0",                       // The video
                "-show_entries", "stream=width,height,bit_rate:format=bit_rate", // Its size and bitrate
                "-of", "compact",                               // One line per stream and one for the file, as key=value pairs
                video,                                          // File to inspect
            ])
            .WithValidation(CommandResultValidation.None)
            .ExecuteBufferedAsync(ct);

        int? width = null, height = null, streamBitrate = null, fileBitrate = null;

        foreach (var line in result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var fields = line.Split('|').Skip(1)
                .Select(field => field.Split('=', 2))
                .Where(pair => pair.Length == 2)
                .ToDictionary(pair => pair[0], pair => pair[1]);

            int? Value(string name) => fields.TryGetValue(name, out var text)
                && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;

            if (line.StartsWith("stream|"))
                (width, height, streamBitrate) = (Value("width"), Value("height"), Value("bit_rate"));
            else if (line.StartsWith("format|"))
                fileBitrate = Value("bit_rate");
        }

        // ffprobe reports the bitrate in bits per second.
        int? bitrateKbps = (streamBitrate ?? fileBitrate) is { } bits ? bits / 1000 : null;

        return width is { } w && height is { } h
            ? (new VideoSize(w, h), bitrateKbps)
            : null;
    }

    /// <summary>Lists the times of a video's keyframes, reading every packet but decoding nothing.</summary>
    private static async Task<IReadOnlyList<TimeSpan>> ProbeKeyframesAsync(string video, CancellationToken ct)
    {
        var result = await Cli.Wrap("ffprobe")
            .WithArguments([
                "-v", "error",                                  // Only log errors
                "-select_streams", "v:0",                       // The video
                "-show_entries", "packet=pts_time,flags",       // Each packet's time and flags; a keyframe's flags start with K
                "-of", "compact",                               // One line per packet, as key=value pairs
                video,                                          // File to inspect
            ])
            .WithValidation(CommandResultValidation.None)
            .ExecuteBufferedAsync(ct);

        var keyframes = new List<TimeSpan>();

        foreach (var line in result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!line.StartsWith("packet|") || !line.Contains("flags=K"))
                continue;

            var fields = line.Split('|').Skip(1)
                .Select(field => field.Split('=', 2))
                .Where(pair => pair.Length == 2)
                .ToDictionary(pair => pair[0], pair => pair[1]);

            if (double.TryParse(fields.GetValueOrDefault("pts_time"), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
                keyframes.Add(TimeSpan.FromSeconds(seconds));
        }

        return keyframes;
    }

    /// <summary>
    /// What the stream is doing right now: the bitrate and frame rate actually going out, frames the
    /// sender has dropped, the size the video is sent at, and the CPU and RAM StreamIt and its ffmpeg
    /// processes take. Nulls where nothing has
    /// been sent yet or the system doesn't say.
    /// </summary>
    public StreamStatistics GetStatistics()
    {
        var (frameRate, bitrateKbps, droppedFrames) = currentSession?.LatestProgress ?? (null, null, null);
        var (cpuPercent, ramBytes) = MeasureCpuAndRam(OwnAndFfmpegProcessIds(), processorTimes);

        return new StreamStatistics(
            bitrateKbps,
            frameRate,
            droppedFrames,
            Settings.Resolution ?? firstVideoSize,
            cpuPercent,
            ramBytes);
    }

    /// <summary>
    /// The video on air right now and how far into it; null before the first video goes out or
    /// while the stream isn't running.
    /// </summary>
    public (string Video, TimeSpan Position)? NowPlaying => currentSession?.OnAir;

    /// <summary>
    /// Raised with the video's path or link when a different video comes on air; not again for the same
    /// one after a reconnect. Raised on a thread of its own, so a slow handler never holds up the stream.
    /// </summary>
    public event Action<string>? OnAirChanged;

    private string? lastOnAir;

    private void RaiseOnAirChanged(string video)
    {
        if (Interlocked.Exchange(ref lastOnAir, video) == video || OnAirChanged is not { } handlers)
            return;

        _ = Task.Run(() =>
        {
            try
            {
                handlers(video);
            }
            catch (Exception e)
            {
                Warn("Something following the stream failed when {Video} came on air: {Error}", video, e.Message);
            }
        });
    }

    /// <summary>What the stream is doing right now.</summary>
    public StreamState State => StateOf(running, restarting, currentSession?.State);

    /// <summary>What a stream is doing, from whether it runs, is starting over, and what its session says.</summary>
    internal static StreamState StateOf(bool running, bool restarting, StreamState? session) => !running ? StreamState.Stopped : session switch
    {
        null when !restarting => StreamState.Connecting,
        null => StreamState.Reconnecting,
        StreamState.Connecting when restarting => StreamState.Reconnecting,
        { } state => state,
    };

    /// <summary>Whether a video streamed from YouTube is arriving slower than it is sent, so the stream falls behind.</summary>
    public bool IsDownloadTooSlow => feeding is { } video && YtDlp.IsWebAddress(video) && currentSession?.IsStarved is true;

    /// <summary>
    /// Ends the video on air early and goes on with the next one; the stream stays connected and
    /// keeps running. Between videos there is nothing to skip: it does nothing and returns false.
    /// </summary>
    public bool Skip()
    {
        if (Interlocked.Exchange(ref skipping, null) is not { } video)
            return false;

        video.Cancel();
        return true;
    }

    /// <summary>
    /// Restarts the sender with the current <see cref="Settings"/> and <see cref="Destination"/>,
    /// resuming where it left off. Does nothing when the stream is not running.
    /// </summary>
    public void RequestRestart()
    {
        if (!running || currentSessionCts is not { } cts)
            return;

        Info("Settings changed; restarting the sender.");
        restartRequested = true;
        cts.Cancel();
    }

    /// <summary>StreamIt's own process and every ffmpeg process on the machine, which are its own.</summary>
    private static IEnumerable<int> OwnAndFfmpegProcessIds()
    {
        yield return Environment.ProcessId;

        foreach (var process in Process.GetProcessesByName("ffmpeg"))
            using (process)
                yield return process.Id;
    }

    /// <summary>Each process's processor time at the last measurement, so the next one covers the time since.</summary>
    private readonly Dictionary<int, (TimeSpan Used, long At)> processorTimes = [];

    /// <summary>
    /// The processes' share of the machine's CPU, over every core, since the last measurement kept in
    /// <paramref name="last"/>, or since a process began when it is new; and their RAM use. Processes
    /// that are gone, or go while being measured, are just left out.
    /// </summary>
    internal static (double? CpuPercent, long? RamBytes) MeasureCpuAndRam(IEnumerable<int> processIds, Dictionary<int, (TimeSpan Used, long At)> last)
    {
        double? cpuPercent = null;
        long? ramBytes = null;

        lock (last)
        {
            var seen = new HashSet<int>();
            foreach (var processId in processIds)
                try
                {
                    using var process = Process.GetProcessById(processId);
                    var used = process.TotalProcessorTime;
                    var (before, elapsed) = last.TryGetValue(processId, out var earlier)
                        ? (earlier.Used, Stopwatch.GetElapsedTime(earlier.At))
                        : (TimeSpan.Zero, DateTime.Now - process.StartTime);
                    if (elapsed > TimeSpan.Zero)
                        cpuPercent = (cpuPercent ?? 0) + Math.Max(0, (used - before) / elapsed) / Environment.ProcessorCount * 100;
                    ramBytes = (ramBytes ?? 0) + process.WorkingSet64;
                    last[processId] = (used, Stopwatch.GetTimestamp());
                    seen.Add(processId);
                }
                catch (SystemException)
                {
                    // The process is gone, or went while being measured.
                }

            foreach (var gone in last.Keys.Except(seen).ToList())
                last.Remove(gone);
        }

        return (cpuPercent, ramBytes);
    }

    /// <summary>
    /// Plays the playlist into the sender again and again. Returns false if no video can be played.
    /// </summary>
    private async Task<bool> FeedAsync(Stream sender, Session session, CancellationToken ct)
    {
        var ends = new Dictionary<string, TimeSpan>(); // Where each kind of stream has got to
        var resume = session.Start;
        Task<Ready?>? ahead = null;                    // The next streamed video, got ready while one plays

        while (!ct.IsCancellationRequested)
        {
            var playedAny = false;
            var passedResume = false;
            string? previous = null;

            // The source is asked for the next video each time, so changes to it show from the
            // next video on; null means the pass is over and it starts from the top.
            while (await Source.GetNextVideoAsync(previous, ct) is { } video)
            {
                previous = video;
                // After a restart, skip ahead to the video that was playing.
                if (resume is not null && video != resume.Video)
                    continue;

                feeding = video;

                // A YouTube link plays from the links yt-dlp gives for it now; a file plays itself.
                // A streamed video was likely got ready while the one before played: looking it up
                // takes seconds, and the stream would stall for them.
                var ready = ahead is { } pending ? await pending : null;
                ahead = null;
                if (ready is null || ready.Video != video || Stopwatch.GetElapsedTime(ready.At) > ReadyFor)
                    ready = await GetReadyAsync(video, ct);
                if (ready is not { Inputs: var inputs, Timeline: var timeline })
                    continue;

                var stoppedAt = resume?.Position ?? TimeSpan.Zero;
                resume = null;
                passedResume |= stoppedAt > TimeSpan.Zero;

                // Stopped at its very end: go on with the next video.
                if (stoppedAt > TimeSpan.Zero && stoppedAt >= timeline.Streams.Values.Max(stream => stream.End) - TimeSpan.FromSeconds(0.25))
                    continue;

                // When the video's own format is what the platforms see, warn once about what they won't take.
                // Re-encoding fixes every one of these, so there is nothing to warn about then.
                // A streamed video isn't checked: that would read all of it over the network.
                if (Settings.VideoBitrateKbps is null && inputs is [var file] && !YtDlp.IsWebAddress(file) && formatChecked.Add(video)
                    && await GetFormatAsync(file, firstVideoSize, ct) is { } format)
                {
                    firstVideoSize ??= format.Size;
                    foreach (var problem in format.Problems)
                        Warn("{Video}: {Problem}", video, problem);
                }

                // The size the stream sends, for the statistics: the first video's own, unless a size
                // is set. Re-encoding without a size keeps the video's own size, so viewers see it either way.
                if (firstVideoSize is null && await ProbeFormatInfoAsync(inputs[0], ct) is { } probed)
                    firstVideoSize = probed.Size;

                // Copying can only start at a keyframe, so start exactly at the one before where it stopped.
                var seek = stoppedAt > TimeSpan.Zero ? await GetKeyframeBeforeAsync(inputs[0], stoppedAt, ct) : TimeSpan.Zero;

                // Start as early as possible without any of its streams overlapping the previous video's.
                // Part-way in, the cut starts at its keyframe, which ffmpeg moves to zero.
                var offset = timeline.Streams.Max(stream =>
                    ends.GetValueOrDefault(stream.Key) - (seek > TimeSpan.Zero ? TimeSpan.Zero : stream.Value.Start));
                session.Played(video, offset, seek);

                // A skip ends this video's feeder early; the sender and the loop carry on with the next.
                using var cut = CancellationTokenSource.CreateLinkedTokenSource(ct);
                skipping = cut;
                ahead = GetNextReadyAsync(video, ct);
                var written = new FeederProgress();
                var skipped = false;
                try
                {
                    await PlayAsync(video, inputs, offset, seek, sender, session, written, ct, cut.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    Info("Skipped {Video}.", video);
                    skipped = true;
                }
                finally
                {
                    skipping = null;
                    session.Preparing();
                }

                // ffmpeg moves a cut so its earliest timestamp is zero. Where decoding starts before zero (B-frames),
                // that makes the cut end this much later; the 10 ms covers what the cut itself rounds up.
                var shift = seek > TimeSpan.Zero
                    ? TimeSpan.FromMilliseconds(10) - timeline.Streams.Values.Min(stream => stream.Start)
                    : TimeSpan.Zero;

                // A skipped video ends where its feeder got to, not at its own end: the next one goes
                // straight after what was sent. The margin covers the time between reports.
                foreach (var (kind, span) in timeline.Streams)
                    ends[kind] = skipped
                        ? offset + written.Time + written.Margin
                        : offset + span.End - seek + shift;
                playedAny = true;

                // The source is asked one thing at a time: the look ahead finishes before the next question.
                if (ahead is not null)
                    await ahead;
            }

            if (resume is not null)
            {
                Warn("{Video} is gone; starting from the first video.", resume.Video);
                resume = null;
                continue;
            }

            // Skipping the end of the last video leaves this pass empty; the next one starts from the first.
            if (!playedAny && !passedResume)
            {
                Error("No playable videos found.");
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The TCP port the current sender session's ffmpeg binds its ZMQ command sockets to.
    /// Incremented for each session so a restarted ffmpeg never inherits a stale connection.
    /// Video commands go to this port; audio commands go to <see cref="ZmqAudioPort"/>.
    /// </summary>
    private volatile int _zmqPort = new Random().Next(20000, 40000);

    /// <summary>The ZMQ port for audio commands; one above the video port so the two filters don't collide.</summary>
    private int ZmqAudioPort => _zmqPort + 1;

    /// <summary>
    /// The sender's sound: always turned down to <see cref="LivestreamSettings.VolumePercent"/> and encoded
    /// again as AAC, so the volume can be changed at runtime via <see cref="SetVolume"/>.
    /// </summary>
    private IEnumerable<string> GetAudioArguments()
    {
        var volume = Math.Clamp(Settings.VolumePercent, 0, 100) / 100.0;
        // The ZMQ bind address needs its colons escaped for the ffmpeg filter parser: each : becomes \\:.
        return
        [
            "-af", $"azmq=b=tcp\\\\:\\\\//127.0.0.1\\\\:{ZmqAudioPort},volume={volume.ToString("0.##", CultureInfo.InvariantCulture)}",
            "-c:a", "aac",
            "-b:a", $"{VideoConvert.AudioBitrateKbps}k",
        ];
    }

    /// <summary>
    /// Changes the stream's volume at runtime, without restarting the sender. The change takes
    /// effect on the next audio frame ffmpeg processes, sent over the ZMQ command socket.
    /// </summary>
    public void SetVolume(int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        Settings.VolumePercent = percent;
        SendZmqCommand(ZmqAudioPort, $"volume volume {(percent / 100.0).ToString("0.###", CultureInfo.InvariantCulture)}");
    }

    /// <summary>
    /// Sends one command to the current sender's ffmpeg over its ZMQ socket, on a background thread
    /// so the caller (the UI) never blocks on the network. A fresh request socket per command keeps
    /// the REQ/REP state consistent across sender restarts. The reply is not read; the command either
    /// applied or didn't, and the next command uses a new socket. Silently ignored when no sender is
    /// running or the command fails.
    /// </summary>
    private void SendZmqCommand(int port, string command)
    {
        if (!running)
            return;

        Task.Run(() => SendZmqCommandCore(port, command));
    }

    /// <summary>
    /// The blocking send itself, separated so tests can call it directly. Swallows every exception:
    /// the sender may not have bound the socket yet, or may have just restarted.
    /// Linger must stay non-zero: TrySendFrame only queues the message, and a zero linger
    /// discards it when the socket is disposed before the background thread transmits it.
    /// </summary>
    internal void SendZmqCommandCore(int port, string command)
    {
        try
        {
            using var socket = new RequestSocket();
            socket.Options.Linger = TimeSpan.FromSeconds(1);
            socket.Connect($"tcp://127.0.0.1:{port}");
            socket.TrySendFrame(TimeSpan.FromMilliseconds(500), command);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>
    /// Changes the stream's resolution at runtime, without restarting the sender. The change takes
    /// effect on the next video frame ffmpeg processes, sent over the ZMQ command socket.
    /// Note: stretches the video, since the pad filter (used for black bars) does not support runtime commands.
    /// Odd dimensions are rejected: H.264 encoders require even width and height.
    /// </summary>
    public void SetResolution(VideoSize? resolution)
    {
        if (resolution is { Width: var w, Height: var h } && (w % 2 != 0 || h % 2 != 0))
            throw new ArgumentException($"Resolution {w}x{h} has odd dimensions; H.264 requires even ones.", nameof(resolution));

        Settings.Resolution = resolution;
        if (resolution is not { Width: var w2, Height: var h2 })
            return;

        SendZmqCommand(_zmqPort, $"scale w {w2}");
        SendZmqCommand(_zmqPort, $"scale h {h2}");
    }

    /// <summary>A video ready to play: what ffmpeg reads for it, and its streams' spans.</summary>
    private sealed record Ready(string Video, IReadOnlyList<string> Inputs, Timeline Timeline, long At);

    /// <summary>
    /// How long a streamed video got ready ahead stays usable. YouTube's links last hours, but a
    /// long video before it can outlast them, so an older one is looked up again.
    /// </summary>
    private static readonly TimeSpan ReadyFor = TimeSpan.FromHours(1);

    /// <summary>A video's inputs and spans; null, with a warning, when it can't be played.</summary>
    private async Task<Ready?> GetReadyAsync(string video, CancellationToken ct)
    {
        if (await GetInputsAsync(video, ct) is not { } inputs)
            return null;

        if (await GetTimelineAsync(inputs, ct) is not { } timeline)
        {
            Warn("Skipping {Video}: could not read its duration.", video);
            return null;
        }

        return new Ready(video, inputs, timeline, Stopwatch.GetTimestamp());
    }

    /// <summary>
    /// Gets the video after <paramref name="video"/> ready while it plays, when it is streamed from
    /// YouTube; files are ready at once. Null when there is nothing to get ready, or it failed: it is
    /// tried again, with its warnings, when its turn comes.
    /// </summary>
    private async Task<Ready?> GetNextReadyAsync(string video, CancellationToken ct)
    {
        // Without yt-dlp nothing is streamed from YouTube, and the source is left alone.
        if (YtDlp is not { } ytDlp)
            return null;

        try
        {
            // After the last video, the next pass starts from the first.
            var next = await Source.GetNextVideoAsync(video, ct) ?? await Source.GetNextVideoAsync(null, ct);
            if (next is null || !YtDlp.IsWebAddress(next))
                return null;

            var inputs = await ytDlp.GetStreamUrlsAsync(next, ct);
            return await GetTimelineAsync(inputs, ct) is { } timeline ? new Ready(next, inputs, timeline, Stopwatch.GetTimestamp()) : null;
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    /// What ffmpeg reads to play a video: the file itself, or for a YouTube link the links its picture
    /// and sound play from right now. Null, with a warning, when it can't be played.
    /// </summary>
    private async Task<IReadOnlyList<string>?> GetInputsAsync(string video, CancellationToken ct)
    {
        if (!YtDlp.IsWebAddress(video))
            return [video];

        if (YtDlp is not { } ytDlp)
        {
            Warn("Skipping {Video}: playing from YouTube needs yt-dlp.", video);
            return null;
        }

        try
        {
            return await ytDlp.GetStreamUrlsAsync(video, ct);
        }
        catch (InvalidOperationException e)
        {
            Warn("Skipping {Video}: {Error}", video, e.Message);
            return null;
        }
    }

    /// <summary>The spans of every input's streams together, as one video; null when any can't be read.</summary>
    internal static async Task<Timeline?> GetTimelineAsync(IReadOnlyList<string> inputs, CancellationToken ct)
    {
        if (inputs is [var single])
            return await GetTimelineAsync(single, ct);

        var timelines = await Task.WhenAll(inputs.Select(input => GetTimelineAsync(input, ct)));
        if (timelines.Any(timeline => timeline is null))
            return null;

        return new Timeline(timelines.SelectMany(timeline => timeline!.Streams)
            .GroupBy(stream => stream.Key, stream => stream.Value)
            .ToDictionary(group => group.Key, group => (group.Min(span => span.Start), group.Max(span => span.End))));
    }

    /// <summary>
    /// ffmpeg's arguments to read a video's inputs from <paramref name="seek"/> on: a file, or a YouTube
    /// video's picture and sound, read in pieces so YouTube sends them fast.
    /// </summary>
    private static IEnumerable<string> InputArguments(IReadOnlyList<string> inputs, TimeSpan seek) =>
    [
        .. inputs.SelectMany(input => (string[])
        [
            .. seek > TimeSpan.Zero
                ? ["-ss", seek.TotalSeconds.ToString("F3", CultureInfo.InvariantCulture)] // Start part-way in, at the keyframe before
                : Array.Empty<string>(),
            .. YtDlp.IsWebAddress(input)
                ? [
                    "-request_size", "10485760",    // Ask in 10 MB pieces: YouTube slows one long request to about real time
                    "-reconnect", "1", "-reconnect_on_network_error", "1", "-reconnect_delay_max", "10", // Ride out network drops
                ]
                : Array.Empty<string>(),
            "-i", input,                            // The video to play, or its picture or its sound
        ]),
        .. inputs.Count > 1
            ? ["-map", "0:v:0", "-map", "1:a:0"]    // Picture from the first, sound from the second
            : Array.Empty<string>(),
    ];

    /// <summary>
    /// How many times faster than real time a video arrives, read the way the stream reads it: the
    /// first <paramref name="sample"/> of it, or all of a shorter one. Below 1, the stream would run
    /// dry while it plays. Null when the video can't be read.
    /// </summary>
    /// <exception cref="InvalidOperationException">A YouTube link could not be turned into playable links.</exception>
    public static async Task<double?> MeasureReadSpeedAsync(string video, YtDlp? ytDlp, TimeSpan sample, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<string> inputs = YtDlp.IsWebAddress(video)
            ? await (ytDlp ?? throw new InvalidOperationException("Playing from YouTube needs yt-dlp.")).GetStreamUrlsAsync(video, cancellationToken)
            : [video];

        var length = await GetDurationAsync(inputs[0], cancellationToken);
        if (length is not { TotalSeconds: > 0 } duration)
            return null;
        if (duration < sample)
            sample = duration;

        var started = Stopwatch.GetTimestamp();
        var result = await Cli.Wrap("ffmpeg")
            .WithArguments([
                "-hide_banner",                             // Skip the version banner
                "-loglevel", "error",                       // Only log errors
                "-nostdin",                                 // Don't read keyboard input
                .. InputArguments(inputs, TimeSpan.Zero),   // Read exactly as the stream does
                "-t", sample.TotalSeconds.ToString("F3", CultureInfo.InvariantCulture), // This much of it
                "-c", "copy",                               // Unchanged, so only the reading is timed
                "-f", "null", "-",                          // And thrown away
            ])
            .WithValidation(CommandResultValidation.None)
            .ExecuteAsync(cancellationToken);

        var elapsed = Stopwatch.GetElapsedTime(started);
        return result.ExitCode == 0 ? sample.TotalSeconds / Math.Max(elapsed.TotalSeconds, 0.001) : null;
    }

    /// <summary>How much of a video its feeder has written so far, from ffmpeg's progress reports.</summary>
    private sealed class FeederProgress
    {
        /// <summary>The time between reports, and so how far behind the last report can be.</summary>
        public static readonly TimeSpan Every = TimeSpan.FromSeconds(0.25);

        public TimeSpan Time { get; private set; }

        /// <summary>Whether the feeder finished and gave its last report, so <see cref="Time"/> is exact.</summary>
        public bool Ended { get; private set; }

        /// <summary>
        /// Room to leave after a cut-off video, so the next can't overlap it: the last frame's length
        /// after a final report, else what may have been written since the last one.
        /// </summary>
        public TimeSpan Margin => Ended ? TimeSpan.FromMilliseconds(50) : Every * 2;

        /// <summary>Reads a progress line; false when the line is something else, like an error.</summary>
        public bool Read(string line)
        {
            if (line == "progress=end")
            {
                Ended = true;
                return true;
            }

            if (line.StartsWith("out_time_us=", StringComparison.Ordinal))
            {
                if (long.TryParse(line.AsSpan(12), CultureInfo.InvariantCulture, out var microseconds) && microseconds > 0)
                    Time = TimeSpan.FromMicroseconds(microseconds);
                return true;
            }

            return line.IndexOf('=') is > 0 and var at && line[..at].All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_');
        }
    }

    private async Task PlayAsync(string video, IReadOnlyList<string> inputs, TimeSpan offset, TimeSpan seek, Stream sender, Session session, FeederProgress written, CancellationToken ct, CancellationToken skip)
    {
        if (seek > TimeSpan.Zero)
            Info("Playing {Video} at {Offset:hh\\:mm\\:ss}, from {Position:hh\\:mm\\:ss\\.ff}", video, offset, seek);
        else
            Info("Playing {Video} at {Offset:hh\\:mm\\:ss}", video, offset);
        var errors = new StringBuilder();

        // A skip asks the feeder to finish, so it writes out what it has and says how far it got;
        // one that doesn't finish soon is stopped outright.
        using var force = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var forceAfterSkip = skip.Register(() => force.CancelAfter(TimeSpan.FromSeconds(3)));

        var result = await Cli.Wrap("ffmpeg")
            .WithArguments([
                "-hide_banner",                             // Skip the version banner
                "-loglevel", "error",                       // Only log errors
                "-nostdin",                                 // Don't read keyboard input
                .. InputArguments(inputs, seek),             // The video, or its picture and its sound
                "-c", "copy",                               // Pass video and audio through unchanged
                "-output_ts_offset", offset.TotalSeconds.ToString("F6", CultureInfo.InvariantCulture), // Continue the timeline where the last video ended
                "-f", "mpegts",                             // Output MPEG-TS, which can be joined end to end
                "-mpegts_flags", "+initial_discontinuity",  // Mark the start as an intended break, not corruption
                "-progress", "pipe:2",                      // Report how much is written, among the errors
                "-stats_period", FeederProgress.Every.TotalSeconds.ToString(CultureInfo.InvariantCulture), // Often, so a skip knows where it cut
                "pipe:1",                                   // Write to standard output, read by the sender
            ])
            .WithStandardOutputPipe(PipeTarget.Create((output, stop) => PassOnAsync(output, sender, session, stop)))
            .WithStandardErrorPipe(PipeTarget.ToDelegate(line =>
            {
                if (!written.Read(line))
                    errors.AppendLine(line);
            }))
            .WithValidation(CommandResultValidation.None)
            .ExecuteAsync(force.Token, skip);

        if (result.ExitCode != 0)
            Warn("Feeder for {Video} exited with code {ExitCode}: {Errors}", video, result.ExitCode, errors.ToString().Trim());
    }

    /// <summary>Passes a feeder's output on to the sender, noting how long the sender takes to have room for it.</summary>
    private static async Task PassOnAsync(Stream output, Stream sender, Session session, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        while (await output.ReadAsync(buffer, ct) is > 0 and var count)
        {
            session.Waiting();
            try
            {
                await sender.WriteAsync(buffer.AsMemory(0, count), ct);
                await sender.FlushAsync(ct);
            }
            finally
            {
                session.Taken();
            }
        }
    }
}
