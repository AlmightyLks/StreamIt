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
    private readonly SemaphoreSlim _wake = new(0);
    private Task? _running;
    private DateTime _listedAt;

    public string Url { get; } = url;

    public string Folder { get; } = folder;

    public YouTubeTabs Tabs { get; } = tabs;

    /// <summary>What the link held when it was last read; null until then. Can be set to what an earlier run read.</summary>
    public YouTubeListing? Listing { get; set; }

    /// <summary>
    /// Whether the link is read again by itself, at the start and every <see cref="RefreshEvery"/>; when
    /// off, only <see cref="RefreshAsync"/> does. What is already listed is downloaded either way.
    /// </summary>
    public bool AutoUpdate { get; set; } = true;

    /// <summary>How many listed videos are not downloaded yet.</summary>
    public int Missing { get; private set; }

    /// <summary>Raised, on a background thread, once the link has been read.</summary>
    public event Action<YouTubeListing>? Listed;

    /// <summary>Raised, on a background thread, with each video's file once it is downloaded.</summary>
    public event Action<string>? Downloaded;

    /// <summary>Raised, on a background thread, when <see cref="Missing"/> has changed.</summary>
    public event Action? MissingChanged;

    /// <summary>Raised, on a background thread, when the link or a video can't be read; says why.</summary>
    public event Action<string>? Failed;

    /// <summary>Starts downloading in the background. Stopped by <see cref="Dispose"/>.</summary>
    public void Start() => _running ??= Task.Run(() => RunAsync(_stopping.Token));

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                try
                {
                    if (Listing is null || (AutoUpdate && DateTime.UtcNow - _listedAt >= RefreshEvery))
                        await ReadAsync(cancellationToken);
                    await DownloadMissingAsync(Listing!, cancellationToken);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Failed?.Invoke(e.Message);
                }

                // Until the next look is due, or the link is read by hand.
                await _wake.WaitAsync(RefreshEvery, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Reads the link now; its new videos are downloaded in the background once started.</summary>
    /// <exception cref="InvalidOperationException">yt-dlp could not read the link.</exception>
    public async Task<YouTubeListing> RefreshAsync(CancellationToken cancellationToken = default)
    {
        var listing = await ReadAsync(cancellationToken);
        _wake.Release();
        return listing;
    }

    private async Task<YouTubeListing> ReadAsync(CancellationToken cancellationToken)
    {
        var listing = await ytDlp.ListAsync(Url, Tabs, cancellationToken);
        Listing = listing;
        _listedAt = DateTime.UtcNow;
        Missing = FindMissing(listing).Count;
        Listed?.Invoke(listing);
        return listing;
    }

    /// <summary>
    /// Downloads every listed video not in the folder yet, in play order. Stops early when the link
    /// was read again meanwhile, so the newer listing is followed instead.
    /// </summary>
    private async Task DownloadMissingAsync(YouTubeListing listing, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Folder);

        var missing = FindMissing(listing);
        Missing = missing.Count;
        MissingChanged?.Invoke();

        foreach (var (video, file) in missing)
        {
            if (Listing != listing)
                return;

            try
            {
                await ytDlp.DownloadAsync(video, file, cancellationToken);
                Missing--;
                Downloaded?.Invoke(file);
            }
            catch (InvalidOperationException e)
            {
                // Private, members-only or removed videos are passed over; the next look tries again.
                Missing--;
                Failed?.Invoke($"{video.Title}: {e.Message}");
            }

            MissingChanged?.Invoke();
        }
    }

    /// <summary>The listed videos not in the folder yet, each with the file it goes to.</summary>
    private List<(YouTubeVideo Video, string File)> FindMissing(YouTubeListing listing) =>
    [
        .. listing.Videos
            .Select((video, index) => (Video: video, File: Path.Combine(Folder, FileName(listing, index, video))))
            .Where(item => FindDownloaded(Folder, item.Video.Id) is null),
    ];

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
