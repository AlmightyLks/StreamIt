using System.ComponentModel;
using System.Globalization;
using CliWrap;

namespace Streamit.Tests.Helpers;

internal static class TestVideos
{
    /// <summary>
    /// Creates a short 30 fps H.264 video with AAC audio. Returns false when ffmpeg isn't installed.
    /// Different <paramref name="pattern"/>s give clips whose frames can be told apart.
    /// </summary>
    public static async Task<bool> TryCreateAsync(
        string path,
        double seconds,
        CancellationToken ct,
        string pattern = "testsrc2",
        string size = "320x240",
        int keyframeSeconds = 1,
        int? videoBitrateKbps = null)
    {
        var length = seconds.ToString(CultureInfo.InvariantCulture);

        try
        {
            await Cli.Wrap("ffmpeg")
                .WithArguments([
                    "-v", "error",                  // Only log errors
                    "-y",                           // Overwrite the file if it exists
                    "-f", "lavfi",                  // Generated input: a moving test picture
                    "-i", $"{pattern}=size={size}:rate=30:duration={length}",
                    "-f", "lavfi",                  // Generated input: a sine tone
                    "-i", $"sine=frequency=440:sample_rate=48000:duration={length}",
                    "-c:v", "libx264",              // H.264 video
                    "-pix_fmt", "yuv420p",          // Common colour format
                    "-g", $"{keyframeSeconds * 30}",    // Keyframe every this many frames
                    .. videoBitrateKbps is { } kbps
                        ? new[]                     // Constant bitrate, as the platforms ask for
                        {
                            "-b:v", $"{kbps}k",
                            "-minrate", $"{kbps}k",
                            "-maxrate", $"{kbps}k",
                            "-bufsize", $"{kbps}k",
                            "-x264-params", "nal-hrd=cbr",
                        }
                        : Array.Empty<string>(),
                    "-c:a", "aac",                  // AAC audio
                    "-ac", "2",                     // Stereo
                    path,                           // Output file
                ])
                .ExecuteAsync(ct);

            return true;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Creates an .mp4 with only a subtitle track: it has a length, but nothing a stream can carry.
    /// </summary>
    public static async Task CreateSubtitleOnlyAsync(string path, CancellationToken ct)
    {
        var subtitles = Path.ChangeExtension(path, ".srt");
        await File.WriteAllTextAsync(subtitles, "1\n00:00:00,000 --> 00:00:01,000\nhello\n", ct);

        await Cli.Wrap("ffmpeg")
            .WithArguments([
                "-v", "error",                      // Only log errors
                "-y",                               // Overwrite the file if it exists
                "-i", subtitles,                    // The subtitle file
                "-c:s", "mov_text",                 // Subtitle format .mp4 can hold
                path,                               // Output file
            ])
            .ExecuteAsync(ct);
    }
}
