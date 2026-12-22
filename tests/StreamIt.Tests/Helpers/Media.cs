using System.Globalization;
using CliWrap;
using CliWrap.Buffered;

namespace StreamIt.Tests.Helpers;

/// <summary>
/// Reads what a stream or video file contains, using ffprobe and ffmpeg.
/// </summary>
internal static class Media
{
    /// <summary>
    /// Decode times of every packet of one stream type ("v" or "a"), in file order.
    /// Works on a file that is still being written.
    /// </summary>
    public static async Task<double[]> GetPacketTimesAsync(string path, string streamType, CancellationToken ct)
    {
        var result = await Cli.Wrap("ffprobe")
            .WithArguments([
                "-v", "error",                                  // Only log errors
                "-select_streams", streamType,                  // Video or audio only
                "-show_entries", "packet=dts_time",             // Print each packet's decode time
                "-of", "default=noprint_wrappers=1:nokey=1",    // One bare number per line, in every ffprobe version
                path,                                           // File to inspect
            ])
            .WithValidation(CommandResultValidation.None)
            .ExecuteBufferedAsync(ct);

        return [.. Lines(result.StandardOutput)
            .Where(line => line != "N/A")
            .Select(line => double.Parse(line, CultureInfo.InvariantCulture))];
    }

    /// <summary>
    /// Decode time and size in bytes of every video packet, in file order.
    /// </summary>
    public static async Task<(double Time, int Bytes)[]> GetPacketSizesAsync(string path, CancellationToken ct)
    {
        var result = await Cli.Wrap("ffprobe")
            .WithArguments([
                "-v", "error",                                  // Only log errors
                "-select_streams", "v",                         // Video only
                "-show_entries", "packet=dts_time,size",        // Each packet's decode time and size
                "-of", "default=noprint_wrappers=1",            // One key=value per line, in every ffprobe version
                path,                                           // File to inspect
            ])
            .WithValidation(CommandResultValidation.None)
            .ExecuteBufferedAsync(ct);

        // Lines come in pairs per packet, in ffprobe's own order: dts_time, then size.
        var values = Lines(result.StandardOutput).Select(line => line.Split('=', 2)).Where(pair => pair.Length == 2).ToArray();
        return [.. values.Chunk(2)
            .Where(pair => pair is [["dts_time", var time], ["size", _]] && time != "N/A")
            .Select(pair => (
                double.Parse(pair[0][1], CultureInfo.InvariantCulture),
                int.Parse(pair[1][1], CultureInfo.InvariantCulture)))];
    }

    /// <summary>
    /// A checksum of every decoded video frame, in display order. Equal checksums mean identical pictures.
    /// </summary>
    public static async Task<string[]> GetFrameChecksumsAsync(string path, CancellationToken ct)
    {
        var result = await Cli.Wrap("ffmpeg")
            .WithArguments([
                "-v", "quiet",                  // The cut-off end of a stopped stream may not decode; that's expected
                "-i", path,                     // File to inspect
                "-map", "0:v:0",                // First video stream only
                "-fps_mode", "passthrough",     // Every decoded frame exactly once, none dropped or repeated
                "-f", "framemd5",               // One checksum line per frame
                "-",                            // To standard output
            ])
            .WithValidation(CommandResultValidation.None)
            .ExecuteBufferedAsync(ct);

        return [.. Lines(result.StandardOutput)
            .Where(line => !line.StartsWith('#'))
            .Select(line => line.Split(',')[^1].Trim())];
    }

    /// <summary>
    /// Width, height and whether it is a keyframe, for every decoded video frame.
    /// </summary>
    public static async Task<(int Width, int Height, bool IsKeyframe, double Time)[]> GetFramesAsync(string path, CancellationToken ct)
    {
        var result = await Cli.Wrap("ffprobe")
            .WithArguments([
                "-v", "error",                                          // Only log errors
                "-select_streams", "v",                                 // Video only
                "-show_entries", "frame=width,height,key_frame,pts_time", // Size, keyframe flag and time of each frame
                "-of", "csv=p=0",                                       // Comma-separated values
                path,                                                   // File to inspect
            ])
            .WithValidation(CommandResultValidation.None)
            .ExecuteBufferedAsync(ct);

        // Field order follows ffprobe's own order: key_frame, pts_time, width, height.
        return [.. Lines(result.StandardOutput)
            .Select(line => line.Split(',', StringSplitOptions.TrimEntries))
            .Where(fields => fields.Length >= 4 && fields[1] != "N/A")
            .Select(fields => (
                int.Parse(fields[2], CultureInfo.InvariantCulture),
                int.Parse(fields[3], CultureInfo.InvariantCulture),
                fields[0] == "1",
                double.Parse(fields[1], CultureInfo.InvariantCulture)))];
    }

    /// <summary>
    /// One property of every stream, like "codec_name", one bare value per stream in ffprobe's own order.
    /// With <paramref name="streamType"/> ("v:0", "a", ...), only the streams it selects.
    /// </summary>
    public static async Task<string[]> GetStreamValuesAsync(string path, string property, CancellationToken ct, string? streamType = null)
    {
        var result = await Cli.Wrap("ffprobe")
            .WithArguments([
                "-v", "error",                                  // Only log errors
                .. streamType is null ? Array.Empty<string>() : ["-select_streams", streamType], // Which streams to read
                "-show_entries", $"stream={property}",          // Print that property of each stream
                "-of", "default=noprint_wrappers=1:nokey=1",    // One bare value per line, in every ffprobe version
                path,                                           // File to inspect
            ])
            .WithValidation(CommandResultValidation.None)
            .ExecuteBufferedAsync(ct);

        return Lines(result.StandardOutput);
    }

    /// <summary>The video's size in pixels.</summary>
    public static async Task<(int Width, int Height)> GetSizeAsync(string path, CancellationToken ct)
    {
        var result = await Cli.Wrap("ffprobe")
            .WithArguments([
                "-v", "error",                                  // Only log errors
                "-select_streams", "v:0",                       // The video
                "-show_entries", "stream=width,height",         // Its size
                "-of", "csv=p=0",                               // Comma-separated values
                path,                                           // File to inspect
            ])
            .WithValidation(CommandResultValidation.None)
            .ExecuteBufferedAsync(ct);

        var fields = Lines(result.StandardOutput).Single().Split(',');
        return (int.Parse(fields[0], CultureInfo.InvariantCulture), int.Parse(fields[1], CultureInfo.InvariantCulture));
    }

    private static string[] Lines(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
