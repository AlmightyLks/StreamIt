using System.Collections.Concurrent;

namespace StreamIt.Engine.Sources;

/// <summary>
/// Plays several sources one after another, each to its end, as one pass. A source without
/// videos is passed over.
/// </summary>
public sealed class MultiSource(IReadOnlyList<LivestreamSource> sources) : LivestreamSource, IDisposable
{
    public IReadOnlyList<LivestreamSource> Sources { get; } = sources;

    /// <summary>
    /// The source each video given out came from, so asking again what follows a video gives the
    /// same answer: the stream asks ahead to get the next video ready while one plays.
    /// </summary>
    private readonly ConcurrentDictionary<string, int> _from = new(StringComparer.Ordinal);

    protected override async Task<string?> NextAsync(string? previous, CancellationToken cancellationToken)
    {
        // The source previous came from goes on after it; the ones after that start from their top.
        var start = previous is not null && _from.TryGetValue(previous, out var from) ? from : 0;
        for (var current = start; current < Sources.Count; current++, previous = null)
            if (await Sources[current].GetNextVideoAsync(previous, cancellationToken) is { } next)
            {
                _from[next] = current;
                return next;
            }

        return null;
    }

    /// <summary>Stops watching every folder among the sources.</summary>
    public void Dispose()
    {
        foreach (var source in Sources.OfType<IDisposable>())
            source.Dispose();
    }
}
