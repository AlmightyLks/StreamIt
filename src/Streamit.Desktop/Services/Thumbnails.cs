using System.Security.Cryptography;
using System.Text;
using CliWrap;
using Streamit.Engine.YouTube;

namespace Streamit.Desktop.Services;

/// <summary>
/// A frame of each video, shown beside its name in the playlist. Frames are pulled out with ffmpeg
/// once into a cache folder, named after the video's path, size and last change, so an edited video
/// gets a new frame and an unchanged one reuses its frame without running ffmpeg again. Only two
/// videos are pulled from at a time, so a big folder doesn't start a thousand ffmpegs.
/// </summary>
public static class Thumbnails
{
    /// <summary>How many ffmpeg runs may pull frames at once.</summary>
    private static readonly SemaphoreSlim Gate = new(2);

    /// <summary>Raised on a worker thread whenever a new frame was pulled into the cache.</summary>
    public static event Action? CacheChanged;

    public static readonly string CacheFolder = Path.Combine(DiskUsage.DataFolder, "thumbnails");

    /// <summary>
    /// The video's frame in the cache, pulling it out first when it isn't there yet. Null when the
    /// video has no readable frame, or ffmpeg isn't there.
    /// </summary>
    public static async Task<string?> GetFileAsync(string video, CancellationToken cancellationToken)
    {
        if (VideoNames.YouTubeVideoOf(video) is { } streamed)
            return await DownloadAsync(streamed, cancellationToken);

        try
        {
            var info = new FileInfo(video);
            if (!info.Exists)
                return null;

            var key = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(
                $"{video}:{info.Length}:{info.LastWriteTimeUtc.Ticks}")));
            var file = Path.Combine(CacheFolder, key + ".jpg");

            if (File.Exists(file))
                return file;

            await Gate.WaitAsync(cancellationToken);
            try
            {
                // Another run may have pulled the same frame while this one waited.
                if (File.Exists(file))
                    return file;
                return await PullAsync(video, file, cancellationToken) ? file : null;
            }
            finally
            {
                Gate.Release();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    /// <summary>A streamed YouTube video's own small picture, downloaded once into the cache.</summary>
    private static async Task<string?> DownloadAsync(YouTubeVideo video, CancellationToken cancellationToken)
    {
        var file = Path.Combine(CacheFolder, $"youtube-{video.Id}.jpg");
        if (File.Exists(file))
            return file;

        await Gate.WaitAsync(cancellationToken);
        try
        {
            if (File.Exists(file))
                return file;

            Directory.CreateDirectory(CacheFolder);
            var picture = await Http.GetByteArrayAsync(video.ThumbnailUrl, cancellationToken);
            await File.WriteAllBytesAsync(file + ".part", picture, cancellationToken);
            File.Move(file + ".part", file, overwrite: true);
            CacheChanged?.Invoke();
            return file;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException)
        {
            return null;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Takes one frame out of the video with ffmpeg, or leaves nothing when it can't.</summary>
    private static async Task<bool> PullAsync(string video, string file, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(CacheFolder);
        var partial = file + ".part";

        // Two seconds in, where most videos have settled past their title card; from the start when
        // the video is shorter than that.
        string[] seeks = ["2", "0"];
        foreach (var seek in seeks)
        {
            try
            {
                await Cli.Wrap("ffmpeg")
                    .WithArguments(
                    [
                        "-hide_banner",              // Skip the version banner
                        "-loglevel", "error",        // Only log errors
                        "-y",                        // Overwrite a leftover partial frame
                        "-ss", seek.Trim(),          // Where in the video the frame comes from
                        "-i", video,                 // The video to take the frame out of
                        "-frames:v", "1",            // One frame only
                        "-vf", "scale=320:-2",       // Small, with an even height for the codecs
                        "-q:v", "5",                 // Good enough for a small picture
                        "-f", "image2",              // The .part name hides the format, so say it
                        partial,
                    ])
                    .WithValidation(CommandResultValidation.None)
                    .ExecuteAsync(cancellationToken);
            }
            catch (Exception)
            {
                // ffmpeg missing or failing leaves no frame to show.
                return false;
            }

            if (File.Exists(partial) && new FileInfo(partial).Length > 0)
            {
                File.Move(partial, file, overwrite: true);
                CacheChanged?.Invoke();
                return true;
            }
        }

        return false;
    }
}
