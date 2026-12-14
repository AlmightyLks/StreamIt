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
            "-maxrate", $"{kbps}k",                         // Never go above it
            "-bufsize", $"{kbps * 2}k",                     // Rate-control window of 2 seconds
            "-force_key_frames", "expr:gte(t,n_forced*2)",  // Keyframe every 2 seconds, as YouTube asks
        ]
        : [
            "-c:v", "copy",                                 // Pass video through unchanged
        ];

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
    /// Plays the playlist into the sender again and again. Returns false if no video can be played.
    /// </summary>
    private async Task<bool> FeedAsync(Stream sender, CancellationToken ct)
    {
        var offset = TimeSpan.Zero;

        while (!ct.IsCancellationRequested)
        {
            var playedAny = false;

            await foreach (var video in Source.GetVideosAsync(ct))
            {
                if (await GetDurationAsync(video, ct) is not { } duration)
                {
                    Write($"Skipping {video}: could not read its duration.");
                    continue;
                }

                await PlayAsync(video, offset, sender, ct);
                offset += duration;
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
                "-re",                                      // Read at real-time speed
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
