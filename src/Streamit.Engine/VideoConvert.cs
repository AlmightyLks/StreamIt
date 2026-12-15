using System.Text;
using CliWrap;
using Streamit.Engine.Sources;

namespace Streamit.Engine;

/// <summary>
/// Converts videos to the stream's format ahead of time, so they can be sent unchanged and no machine
/// has to re-encode while streaming. A folder converted on a strong PC can stream from a small VPS.
/// </summary>
public static class VideoConvert
{
    /// <summary>Audio bitrate of converted videos, in kbit/s.</summary>
    const int AudioBitrateKbps = 160;

    /// <summary>
    /// Converts one video to H.264 and AAC at the profile's size, frame rate and bitrate, with a keyframe
    /// every 2 seconds. A video whose output exists already is left as it is, so converted videos are cached.
    /// Throws when ffmpeg failed, with its error.
    /// </summary>
    public static async Task ConvertAsync(string input, string output, ConversionProfile profile, CancellationToken ct)
    {
        if (File.Exists(output))
            return;

        // Converted next to the output and moved into place, so an interrupted conversion can't
        // leave a half-written file behind that later runs would take as a cached one.
        var partial = output + ".part";
        var errors = new StringBuilder();

        var result = await Cli.Wrap("ffmpeg")
            .WithArguments([
                "-hide_banner",                                 // Skip the version banner
                "-loglevel", "error",                           // Only log errors
                "-y",                                           // Overwrite a partial conversion left over from an earlier run
                .. profile.Encoder.GetGlobalArguments(),        // The GPU device, when the encoder needs one
                "-i", input,                                    // The video to convert
                .. profile.Encoder.GetEncodeArguments(profile.BitrateKbps), // H.264 at a constant bitrate, a keyframe every 2 seconds
                .. profile.Encoder.GetFilterArguments(profile.Resolution, profile.FrameRate), // One size and frame rate for every video
                "-c:a", "aac",                                  // AAC audio
                "-b:a", $"{AudioBitrateKbps}k",                 // At one bitrate
                "-f", "mp4",                                    // The .part name hides the format, so say it
                partial,                                        // Output file, moved into place below
            ])
            .WithStandardErrorPipe(PipeTarget.ToStringBuilder(errors))
            .WithValidation(CommandResultValidation.None)
            .ExecuteAsync(ct);

        if (result.ExitCode != 0)
        {
            File.Delete(partial);
            throw new InvalidOperationException($"ffmpeg could not convert {input}: {errors.ToString().Trim()}");
        }

        File.Move(partial, output, overwrite: true);
    }

    /// <summary>
    /// Converts every video in a folder and its subfolders into <paramref name="outputFolder"/>, keeping the
    /// folder structure and the names, with the extension changed to .mp4. Videos whose output exists already
    /// are skipped, so a run picks up where the last one stopped, and one that can't be converted doesn't
    /// stop the others. Reports progress through <paramref name="log"/> and returns how many videos it converted.
    /// </summary>
    public static async Task<int> PrepareAsync(string folder, string outputFolder, ConversionProfile profile,
        Action<LogEntry>? log = null, CancellationToken ct = default)
    {
        var converted = 0;

        await foreach (var video in new FolderSource(folder).GetVideosAsync(ct))
        {
            var output = Path.ChangeExtension(Path.Combine(outputFolder, Path.GetRelativePath(folder, video)), ".mp4");
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);

            try
            {
                if (File.Exists(output))
                {
                    log?.Invoke(new(LogSeverity.Information, "Already converted: {Video}", video));
                    continue;
                }

                log?.Invoke(new(LogSeverity.Information, "Converting {Video} to {Output}", video, output));
                await ConvertAsync(video, output, profile, ct);
                converted++;
            }
            catch (InvalidOperationException e)
            {
                log?.Invoke(new(LogSeverity.Warning, "{Error}", e.Message));
            }
        }

        return converted;
    }
}
