using System.Globalization;
using System.Text;
using CliWrap;
using CliWrap.Buffered;
using Streamit.Engine.Destinations;
using Streamit.Engine.Sources;

namespace Streamit.Engine;

public class Livestream
{
    public required LivestreamSource Source { get; set; }
    public required LivestreamDestination Destination { get; set; }
    public required LivestreamSettings Settings { get; set; }
    public Action<string>? Log { get; set; }

    /// <summary>
    /// How fast to send, as a multiple of real time. Only tests change it, to run quicker.
    /// </summary>
    internal double ReadRate { get; init; } = 1;

    /// <summary>
    /// Streams the source's videos to the destination, looping until cancelled.
    /// One sender ffmpeg stays connected; each video is fed into it in turn.
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        var hasVideos = true;

        var result = await Cli.Wrap("ffmpeg")
            .WithArguments([
                "-hide_banner",                         // Skip the version banner
                "-loglevel", "warning",                 // Only log warnings and errors
                "-readrate", ReadRate.ToString(CultureInfo.InvariantCulture), // Send at real-time speed, on one clock for the whole stream
                "-f", "mpegts",                         // Input is MPEG-TS
                "-i", "pipe:0",                         // Read it from standard input, written by the feeders
                .. GetVideoArguments(),                 // Copy or re-encode the video
                "-c:a", "copy",                         // Pass audio through unchanged
                .. Destination.GetOutputArguments(),    // Where the stream goes
            ])
            .WithStandardInputPipe(PipeSource.Create(async (input, ct) => hasVideos = await FeedAsync(input, ct)))
            .WithStandardErrorPipe(PipeTarget.ToDelegate(line => Write($"Sender: {line}")))
            .WithValidation(CommandResultValidation.None)
            .ExecuteAsync(cancellationToken);

        // Without videos the sender gets no input and fails, which is expected.
        if (result.ExitCode != 0 && hasVideos)
            throw new InvalidOperationException($"The sender ffmpeg exited with code {result.ExitCode}.");
    }

    private void Write(string message) => Log?.Invoke(Destination.Redact(message));

    internal IEnumerable<string> GetVideoArguments() => Settings.VideoBitrateKbps is { } kbps
        ? [
            "-c:v", "libx264",                              // Re-encode as H.264
            "-preset", "veryfast",                          // Trade a little quality for low CPU use
            "-pix_fmt", "yuv420p",                          // Colour format every player supports
            "-b:v", $"{kbps}k",                             // Target bitrate
            "-minrate", $"{kbps}k",                         // Never go below it
            "-maxrate", $"{kbps}k",                         // Never go above it
            "-bufsize", $"{kbps}k",                         // Rate-control window of 1 second, so the rate stays steady
            "-x264-params", "nal-hrd=cbr:force-cfr=1",      // True constant bitrate, padding calm scenes, as Twitch and YouTube ask
            "-force_key_frames", "expr:gte(t,n_forced*2)",  // Keyframe every 2 seconds, as YouTube asks
            .. GetFilterArguments(),                        // Fixed size and frame rate, if set
        ]
        : [
            "-c:v", "copy",                                 // Pass video through unchanged
        ];

    private IEnumerable<string> GetFilterArguments()
    {
        string[] filters =
        [
            .. Settings.Resolution is { Width: var w, Height: var h }
                ? [
                    $"scale={w}:{h}:force_original_aspect_ratio=decrease:force_divisible_by=2", // Fit inside, keeping the shape
                    $"pad={w}:{h}:(ow-iw)/2:(oh-ih)/2",     // Centre it, with black bars around
                    "setsar=1",                             // Square pixels
                ]
                : Array.Empty<string>(),
            .. Settings.FrameRate is { } fps ? [$"fps={fps}"] : Array.Empty<string>(), // Drop or repeat frames to match
        ];

        return filters.Length == 0 ? [] : ["-vf", string.Join(',', filters)];
    }

    internal static async Task<TimeSpan?> GetDurationAsync(string video, CancellationToken ct)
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

    /// <param name="readWholeUpTo">Videos up to this long are read in full; longer ones only at their start and end.</param>
    internal static async Task<Timeline?> GetTimelineAsync(string video, CancellationToken ct, double readWholeUpTo = 30)
    {
        if (await GetDurationAsync(video, ct) is not { } duration)
            return null;

        // Long videos: only the first 100 packets and the last 10 seconds, so they stay quick to inspect.
        // Two separate calls, because several ranges in one call aren't read on every system.
        var tail = Math.Max(0, duration.TotalSeconds - 10).ToString("F3", CultureInfo.InvariantCulture);
        string[][] ranges = duration.TotalSeconds <= readWholeUpTo
            ? [[]]
            : [["-read_intervals", "%+#100"], ["-read_intervals", $"{tail}%"]];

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
                group => (TimeSpan.FromSeconds(group.Min(s => s.Start)), TimeSpan.FromSeconds(group.Max(s => s.End))));

        return streams.Count > 0 ? new Timeline(streams) : null;
    }

    /// <summary>
    /// Lists each packet's stream, decode time and length, and each stream's kind, as ffprobe's compact output.
    /// </summary>
    private static async Task<string> ProbePacketsAsync(string video, string[] range, CancellationToken ct)
    {
        var result = await Cli.Wrap("ffprobe")
            .WithArguments([
                "-v", "error",                                  // Only log errors
                .. range,                                       // Which part of the file to read; all of it when empty
                "-show_entries",
                "packet=stream_index,dts_time,duration_time:stream=index,codec_type", // Each packet's stream, decode time and length; each stream's kind
                "-of", "compact",                               // One line per packet or stream, as key=value pairs
                video,                                          // File to inspect
            ])
            .WithValidation(CommandResultValidation.None)
            .ExecuteBufferedAsync(ct);

        return result.StandardOutput;
    }

    /// <summary>
    /// Plays the playlist into the sender again and again. Returns false if no video can be played.
    /// </summary>
    private async Task<bool> FeedAsync(Stream sender, CancellationToken ct)
    {
        var ends = new Dictionary<string, TimeSpan>(); // Where each kind of stream has got to

        while (!ct.IsCancellationRequested)
        {
            var playedAny = false;

            await foreach (var video in Source.GetVideosAsync(ct))
            {
                if (await GetTimelineAsync(video, ct) is not { } timeline)
                {
                    Write($"Skipping {video}: could not read its duration.");
                    continue;
                }

                // Start as early as possible without any of its streams overlapping the previous video's.
                var offset = timeline.Streams.Max(stream => ends.GetValueOrDefault(stream.Key) - stream.Value.Start);
                await PlayAsync(video, offset, sender, ct);

                foreach (var (kind, span) in timeline.Streams)
                    ends[kind] = offset + span.End;
                playedAny = true;
            }

            if (!playedAny)
            {
                Write("No playable videos found.");
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Feeds one video into the sender, shifted by <paramref name="offset"/> so timestamps continue
    /// where the previous video ended.
    /// </summary>
    private async Task PlayAsync(string video, TimeSpan offset, Stream sender, CancellationToken ct)
    {
        Write($"Playing {video} at {offset:hh\\:mm\\:ss}");
        var errors = new StringBuilder();

        var result = await Cli.Wrap("ffmpeg")
            .WithArguments([
                "-hide_banner",                             // Skip the version banner
                "-loglevel", "error",                       // Only log errors
                "-nostdin",                                 // Don't read keyboard input
                "-i", video,                                // The video to play
                "-c", "copy",                               // Pass video and audio through unchanged
                "-output_ts_offset", offset.TotalSeconds.ToString("F6", CultureInfo.InvariantCulture), // Continue the timeline where the last video ended
                "-f", "mpegts",                             // Output MPEG-TS, which can be joined end to end
                "-mpegts_flags", "+initial_discontinuity",  // Mark the start as an intended break, not corruption
                "pipe:1",                                   // Write to standard output, read by the sender
            ])
            .WithStandardOutputPipe(PipeTarget.ToStream(sender))
            .WithStandardErrorPipe(PipeTarget.ToStringBuilder(errors))
            .WithValidation(CommandResultValidation.None)
            .ExecuteAsync(ct);

        if (result.ExitCode != 0)
            Write($"Feeder for {video} exited with code {result.ExitCode}: {errors.ToString().Trim()}");
    }
}
