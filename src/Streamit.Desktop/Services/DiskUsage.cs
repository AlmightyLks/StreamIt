namespace Streamit.Desktop.Services;

/// <summary>
/// Streamit's own folders on disk: the videos converted ahead of time and the logs, with how much
/// room they take and a way to clear the videos, which are a cache.
/// </summary>
public static class DiskUsage
{
    public static readonly string DataFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "streamit");

    public static readonly string PreparedFolder = Path.Combine(DataFolder, "prepared");

    public static readonly string ThumbnailsFolder = Path.Combine(DataFolder, "thumbnails");

    public static readonly string LogsFolder = Path.Combine(DataFolder, "logs");

    /// <summary>
    /// Measures the folders on worker threads, so a big folder doesn't hold up the interface.
    /// Folders that are missing or can't be read count as empty.
    /// </summary>
    public static async Task<(long Prepared, long Thumbnails, long Logs)> MeasureAsync()
    {
        var prepared = Task.Run(() => FolderSize(PreparedFolder));
        var thumbnails = Task.Run(() => FolderSize(ThumbnailsFolder));
        var logs = Task.Run(() => FolderSize(LogsFolder));
        return (await prepared, await thumbnails, await logs);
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
