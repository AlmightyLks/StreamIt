using System.Globalization;
using Avalonia.Media.Imaging;
using CliWrap;

namespace StreamIt.Desktop.Services;

/// <summary>
/// Grabs a still frame of the video on air, which the live view shows as the preview image.
/// </summary>
public static class PreviewGrabber
{
    /// <summary>
    /// One frame at <paramref name="position"/>, scaled to fit <paramref name="width"/>; null when
    /// the video can't be read or is gone.
    /// </summary>
    public static async Task<Bitmap?> GrabAsync(string video, TimeSpan position, int width, CancellationToken cancellationToken)
    {
        try
        {
            using var frame = new MemoryStream();
            var result = await Cli.Wrap("ffmpeg")
                .WithArguments([
                    "-hide_banner",                          // Skip the version banner
                    "-loglevel", "error",                    // Only log errors
                    "-nostdin",                              // Don't read keyboard input
                    "-ss", position.TotalSeconds.ToString("F3", CultureInfo.InvariantCulture), // Jump to the position
                    "-i", video,                             // The video on air
                    "-frames:v", "1",                        // One frame
                    "-vf", $"scale={width}:-2",              // Scaled to fit the width, height kept even
                    "-f", "image2",                          // A single picture
                    "-vcodec", "bmp",                        // As a bitmap, which decodes anywhere
                    "pipe:1",                                // Written to standard output
                ])
                .WithStandardOutputPipe(PipeTarget.ToStream(frame))
                .WithValidation(CommandResultValidation.None)
                .ExecuteAsync(cancellationToken);

            if (result.ExitCode != 0 || frame.Length is 0)
                return null;

            frame.Position = 0;
            return Bitmap.DecodeToWidth(frame, width);
        }
        catch (Exception)
        {
            // A preview that can't be read is just left as it was.
            return null;
        }
    }
}
