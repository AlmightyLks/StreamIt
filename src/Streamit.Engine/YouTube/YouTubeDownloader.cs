using System.Globalization;

namespace Streamit.Engine.YouTube;

/// <summary>
/// Keeps a folder filled with a channel's or playlist's videos: downloads each one missing, in play
/// order, then looks again for new ones every so often. A <see cref="Sources.FolderSource"/> watching
/// the folder plays them as they land. Files are named so the folder's name order is the play order.
/// </summary>
/// <param name="tabs">For a channel, which of its tabs to download.</param>
public sealed class YouTubeDownloader(YtDlp ytDlp, string url, string folder, YouTubeTabs tabs = YouTubeTabs.Videos) : IDisposable
{
    /// <summary>How often the channel or playlist is looked at again for new videos.</summary>
    public static TimeSpan RefreshEvery { get; set; } = TimeSpan.FromMinutes(30);

    private readonly CancellationTokenSource _stopping = new();
    private Task? _running;

    public string Url { get; } = url;

    public string Folder { get; } = folder;

    public YouTubeTabs Tabs { get; } = tabs;

    /// <summary>What the link held when it was last read; null until then.</summary>
    public YouTubeListing? Listing { get; private set; }

    /// <summary>How many listed videos are not downloaded yet.</summary>
    public int Missing { get; private set; }

    /// <summary>Raised, on a background thread, once the link has been read.</summary>
    public event Action<YouTubeListing>? Listed;

    /// <summary>Raised, on a background thread, with each video's file once it is downloaded.</summary>
    public event Action<string>? Downloaded;

    /// <summary>Raised, on a background thread, when the link or a video can't be read; says why.</summary>
    public event Action<string>? Failed;

    /// <summary>Starts downloading in the background. Stopped by <see cref="Dispose"/>.</summary>
    public void Start() => _running ??= Task.Run(() => RunAsync(_stopping.Token));

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await DownloadMissingAsync(cancellationToken);
                await Task.Delay(RefreshEvery, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                Failed?.Invoke(e.Message);
                try
                {
                    await Task.Delay(RefreshEvery, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    /// <summary>Reads the link, then downloads every video not in the folder yet, in play order.</summary>
    public async Task DownloadMissingAsync(CancellationToken cancellationToken = default)
    {
        var listing = await ytDlp.ListAsync(Url, Tabs, cancellationToken);
        Listing = listing;
        Directory.CreateDirectory(Folder);

        var missing = listing.Videos
            .Select((video, index) => (Video: video, File: Path.Combine(Folder, FileName(listing, index, video))))
            .Where(item => FindDownloaded(Folder, item.Video.Id) is null)
            .ToList();
        Missing = missing.Count;
        Listed?.Invoke(listing);

        foreach (var (video, file) in missing)
        {
            try
            {
                await ytDlp.DownloadAsync(video, file, cancellationToken);
                Downloaded?.Invoke(file);
            }
            catch (InvalidOperationException e)
            {
                // Private, members-only or removed videos are passed over; the next look tries again.
                Failed?.Invoke($"{video.Title}: {e.Message}");
            }

            Missing--;
        }
    }

    /// <summary>
    /// A video's file name: what orders it (a channel's upload date, a playlist's place), its title,
    /// and its id, which finds it again when the title changes.
    /// </summary>
    internal static string FileName(YouTubeListing listing, int index, YouTubeVideo video)
    {
        var order = listing.IsChannel && video.Uploaded is { } uploaded
            ? uploaded.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : (index + 1).ToString("D4", CultureInfo.InvariantCulture);

        var invalid = Path.GetInvalidFileNameChars().Concat(['/', '\\', ':', '*', '?', '"', '<', '>', '|']).ToHashSet();
        var title = new string([.. video.Title.Select(c => invalid.Contains(c) || char.IsControl(c) ? ' ' : c)]).Trim();
        if (title.Length > 120)
            title = title[..120].TrimEnd();

        return $"{order} {title} [{video.Id}].mp4";
    }

    /// <summary>
    /// The folder a link's videos are downloaded into inside <paramref name="root"/>: named after the
    /// channel, playlist or single video, told apart by the whole link.
    /// </summary>
    public static string FolderFor(string root, string url)
    {
        var name = "youtube";
        if (Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            var query = uri.Query.TrimStart('?').Split('&');
            var list = query.FirstOrDefault(part => part.StartsWith("list=", StringComparison.Ordinal))
                ?? query.FirstOrDefault(part => part.StartsWith("v=", StringComparison.Ordinal));
            name = list?[(list.IndexOf('=') + 1)..] ?? uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(part => part is not ("channel" or "c" or "user")) ?? name;
        }

        name = new string([.. name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '@' ? c : '_')]);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(url.Trim())))[..8].ToLowerInvariant();
        return Path.Combine(root, $"{name}-{hash}");
    }

    /// <summary>The downloaded file of a video, found by its id; null when it isn't there.</summary>
    public static string? FindDownloaded(string folder, string id) =>
        Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.mp4").FirstOrDefault(file => file.EndsWith($"[{id}].mp4", StringComparison.Ordinal))
            : null;

    // Only cancelled, not disposed: the background loop may still be reading the token.
    public void Dispose() => _stopping.Cancel();
}
