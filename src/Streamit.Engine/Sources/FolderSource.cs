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

    public override async IAsyncEnumerable<string> GetVideosAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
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
}
