using System.Collections.Frozen;
using System.Runtime.CompilerServices;

namespace Streamit.Engine.Sources;

/// <summary>
/// Plays every video file in a folder and its subfolders, in name order.
/// </summary>
public class FolderSource(string path) : LivestreamSource
{
    /// <summary>
    /// File extensions treated as videos, ignoring case. Files that turn out not to be playable are skipped while streaming.
    /// </summary>
    public static FrozenSet<string> VideoExtensions { get; } = FrozenSet.Create(
        StringComparer.OrdinalIgnoreCase,
        ".mp4", ".m4v", ".mkv", ".mov", ".avi", ".webm", ".wmv", ".flv",
        ".ts", ".mts", ".m2ts", ".mpg", ".mpeg", ".3gp", ".ogv");

    public string Path { get; init; } = path;

    /// <summary>This pass's listing, so one pass plays one snapshot of the folder.</summary>
    private string[] pass = [];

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

    public override async Task<string?> GetNextVideoAsync(string? previous = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // A new pass reads the folder again, so files added or removed show up when it starts over.
        // previous not being in the listing means it is gone, and the pass starts over from the top.
        if (previous is null || !pass.Contains(previous, StringComparer.Ordinal))
            pass = await GetVideosAsync(cancellationToken).ToArrayAsync(cancellationToken);

        var index = previous is null ? -1 : Array.IndexOf(pass, previous);
        return index + 1 < pass.Length ? pass[index + 1] : null;
    }
}
