using System.Collections.Frozen;
using System.Runtime.CompilerServices;

namespace Streamit.Engine.Sources;

/// <summary>
/// Plays every video file in a folder and its subfolders, in name order. While it watches the
/// folder, videos added to it join the pass that is playing; otherwise they join the next pass.
/// </summary>
public sealed class FolderSource(string path) : LivestreamSource, IDisposable
{
    /// <summary>
    /// File extensions treated as videos, ignoring case. Files that turn out not to be playable are skipped while streaming.
    /// </summary>
    public static FrozenSet<string> VideoExtensions { get; } = FrozenSet.Create(
        StringComparer.OrdinalIgnoreCase,
        ".mp4", ".m4v", ".mkv", ".mov", ".avi", ".webm", ".wmv", ".flv",
        ".ts", ".mts", ".m2ts", ".mpg", ".mpeg", ".3gp", ".ogv");

    /// <summary>
    /// How long the folder must stay quiet before a change counts, so a video still being copied
    /// in is not picked up half-written.
    /// </summary>
    public static TimeSpan SettleTime { get; set; } = TimeSpan.FromSeconds(2);

    public string Path { get; init; } = path;

    /// <summary>This pass's listing, so one pass plays one snapshot of the folder.</summary>
    private string[] pass = [];

    /// <summary>A video of this pass found deleted, so asking again what follows it gives the same answer.</summary>
    private string? gone;

    /// <summary>Whether the folder changed since this pass's listing was read.</summary>
    private volatile bool changed;

    private FileSystemWatcher? watcher;
    private Timer? settle;

    /// <summary>
    /// Raised, on a background thread, once videos were added to the folder, removed or renamed
    /// and it has been quiet for <see cref="SettleTime"/>. Only while watching.
    /// </summary>
    public event Action? Changed;

    /// <summary>Whether the folder is being watched for new videos.</summary>
    public bool IsWatching => watcher is not null;

    /// <summary>
    /// Starts watching the folder, so new videos are found while it plays. Stopped by <see cref="Dispose"/>.
    /// </summary>
    public void StartWatching()
    {
        if (watcher is not null)
            return;

        settle = new Timer(_ =>
        {
            changed = true;
            Changed?.Invoke();
        });

        // Writes count too, so a long copy keeps pushing the settle time back until it is done.
        watcher = new FileSystemWatcher(Path)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
        };
        watcher.Created += Wait;
        watcher.Deleted += Wait;
        watcher.Renamed += Wait;
        watcher.Changed += Wait;
        watcher.EnableRaisingEvents = true;
    }

    private void Wait(object sender, FileSystemEventArgs args) => settle?.Change(SettleTime, Timeout.InfiniteTimeSpan);

    public void Dispose()
    {
        watcher?.Dispose();
        settle?.Dispose();
        watcher = null;
        settle = null;
    }

    /// <summary>Every video in the folder, excluded ones too, in name order.</summary>
    public async IAsyncEnumerable<string> GetVideosAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var videos = Directory.EnumerateFiles(Path, "*", SearchOption.AllDirectories)
            .Where(file => VideoExtensions.Contains(System.IO.Path.GetExtension(file)))
            .Order(StringComparer.Ordinal);

        foreach (var video in videos)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return video;
        }
    }

    protected override async Task<string?> NextAsync(string? previous, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // A new pass reads the folder again, and so does a change seen while watching, so new files
        // that sort after the one on air still play this pass.
        var known = previous is not null && (previous == gone || pass.Contains(previous, StringComparer.Ordinal));
        if (previous is null || changed || !known)
        {
            changed = false;
            pass = await GetVideosAsync(cancellationToken).ToArrayAsync(cancellationToken);
            gone = known && !pass.Contains(previous, StringComparer.Ordinal) ? previous : null;
        }

        if (previous is null)
            return pass.FirstOrDefault();

        var index = Array.IndexOf(pass, previous);
        if (index >= 0)
            return index + 1 < pass.Length ? pass[index + 1] : null;

        // previous is gone. Deleted while on air, the pass carries on after where it stood;
        // unknown to this pass, the pass starts over from the top.
        return known ? pass.FirstOrDefault(video => string.CompareOrdinal(video, previous) > 0) : pass.FirstOrDefault();
    }
}
