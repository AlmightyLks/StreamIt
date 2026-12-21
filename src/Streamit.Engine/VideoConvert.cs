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
    internal const int AudioBitrateKbps = 160;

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

        try
        {
            var result = await Cli.Wrap("ffmpeg")
                .WithArguments([
                    "-hide_banner",                             // Skip the version banner
                    "-loglevel", "error",                       // Only log errors
                    "-y",                                       // Overwrite a partial conversion left over from an earlier run
                    .. profile.Encoder.GetGlobalArguments(),    // The GPU device, when the encoder needs one
                    "-i", input,                                // The video to convert
                    .. profile.Encoder.GetEncodeArguments(profile.BitrateKbps), // H.264 at a constant bitrate, a keyframe every 2 seconds
                    .. profile.Encoder.GetFilterArguments(profile.Resolution, profile.FrameRate), // One size and frame rate for every video
                    "-c:a", "aac",                              // AAC audio
                    "-b:a", $"{AudioBitrateKbps}k",             // At one bitrate
                    "-f", "mp4",                                // The .part name hides the format, so say it
                    partial,                                    // Output file, moved into place below
                ])
                .WithStandardErrorPipe(PipeTarget.ToStringBuilder(errors))
                .WithValidation(CommandResultValidation.None)
                .ExecuteAsync(ct);

            if (result.ExitCode != 0)
                throw new InvalidOperationException($"ffmpeg could not process {input}: {errors.ToString().Trim()}");

            File.Move(partial, output, overwrite: true);
        }
        finally
        {
            // A failed or cancelled conversion leaves no half-written file behind.
            if (File.Exists(partial))
                File.Delete(partial);
        }
    }

    /// <summary>
    /// Where a video of <paramref name="folder"/> goes once converted into <paramref name="outputFolder"/>: at the
    /// same place below it, with the extension changed to .mp4.
    /// </summary>
    public static string GetPreparedPath(string folder, string outputFolder, string video) =>
        Path.ChangeExtension(Path.Combine(outputFolder, Path.GetRelativePath(folder, video)), ".mp4");

    /// <summary>
    /// Converts every video of a folder source into <paramref name="outputFolder"/>, keeping the folder
    /// structure and the names, with the extension changed to .mp4. Excluded videos are left out. Videos
    /// whose output exists already are skipped, so a run picks up where the last one stopped, and one that
    /// can't be converted doesn't stop the others. Reports progress through <paramref name="log"/>.
    /// </summary>
    /// <returns>
    /// How many videos it converted, and a source over the converted videos that excludes the copies of
    /// the excluded ones, which an earlier run may have converted.
    /// </returns>
    public static async Task<PrepareResult> PrepareAsync(FolderSource source, string outputFolder, ConversionProfile profile,
        Action<LogEntry>? log = null, CancellationToken ct = default)
    {
        var converted = 0;
        var prepared = new FolderSource(outputFolder);
        Directory.CreateDirectory(outputFolder);

        await foreach (var video in source.GetVideosAsync(ct))
        {
            var output = GetPreparedPath(source.Path, outputFolder, video);
            if (source.Excluded.Contains(video))
            {
                prepared.Exclude(output);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(output)!);

            try
            {
                if (File.Exists(output))
                {
                    log?.Invoke(new(LogSeverity.Information, "Already processed: {Video}", video));
                    continue;
                }

                log?.Invoke(new(LogSeverity.Information, "Processing {Video} to {Output}", video, output));
                await ConvertAsync(video, output, profile, ct);
                converted++;
            }
            catch (InvalidOperationException e)
            {
                log?.Invoke(new(LogSeverity.Warning, "{Error}", e.Message));
            }
        }

        return new(converted, prepared);
    }
}

/// <summary>What converting a folder ahead of time did, and the converted videos to stream.</summary>
public sealed record PrepareResult(int Converted, FolderSource Source);
