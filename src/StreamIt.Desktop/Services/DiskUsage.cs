namespace StreamIt.Desktop.Services;

/// <summary>
/// StreamIt's own folders on disk: the videos converted ahead of time and the logs, with how much
/// room they take and a way to clear the videos, which are a cache.
/// </summary>
public static class DiskUsage
{
    public static readonly string DataFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "streamit");

    /// <summary>Where videos processed ahead of time go; the default until the user picks another.</summary>
    public static string PreparedFolder { get; set; } = Path.Combine(DataFolder, "prepared");

    /// <summary>The folder processed videos go to when the user has not picked one.</summary>
    public static string DefaultPreparedFolder { get; } = Path.Combine(DataFolder, "prepared");

    public static readonly string ThumbnailsFolder = Path.Combine(DataFolder, "thumbnails");

    public static readonly string LogsFolder = Path.Combine(DataFolder, "logs");

    /// <summary>Where YouTube sources that are downloaded keep their videos.</summary>
    public static readonly string YouTubeFolder = Path.Combine(DataFolder, "youtube");

    /// <summary>
    /// Measures the folders on worker threads, so a big folder doesn't hold up the interface.
    /// Folders that are missing or can't be read count as empty.
    /// </summary>
    public static async Task<(long Prepared, long YouTube, long Thumbnails, long Logs)> MeasureAsync()
    {
        var prepared = Task.Run(() => FolderSize(PreparedFolder));
        var youTube = Task.Run(() => FolderSize(YouTubeFolder));
        var thumbnails = Task.Run(() => FolderSize(ThumbnailsFolder));
        var logs = Task.Run(() => FolderSize(LogsFolder));
        return (await prepared, await youTube, await thumbnails, await logs);
    }

    /// <summary>Deletes the converted-ahead videos; they are remade the next time they are needed.</summary>
    public static void ClearPrepared()
    {
        if (Directory.Exists(PreparedFolder))
            Directory.Delete(PreparedFolder, true);
    }

    private static long FolderSize(string folder)
    {
        if (!Directory.Exists(folder))
            return 0;

        try
        {
            long total = 0;
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                try
                {
                    total += new FileInfo(file).Length;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
            return total;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>A size in bytes, in words like "1.2 GB".</summary>
    public static string Format(long bytes) => bytes switch
    {
        >= 1_000_000_000 => $"{bytes / 1_000_000_000.0:0.#} GB",
        >= 1_000_000 => $"{bytes / 1_000_000.0:0.#} MB",
        >= 1_000 => $"{bytes / 1_000.0:0.#} kB",
        _ => $"{bytes} B",
    };
}
