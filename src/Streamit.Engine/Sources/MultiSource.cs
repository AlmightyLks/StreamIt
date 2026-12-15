namespace Streamit.Engine.Sources;

/// <summary>
/// Plays several sources one after another, each to its end, as one pass. A source without
/// videos is passed over.
/// </summary>
public sealed class MultiSource(IReadOnlyList<LivestreamSource> sources) : LivestreamSource, IDisposable
{
    public IReadOnlyList<LivestreamSource> Sources { get; } = sources;

    /// <summary>The source the last video came from.</summary>
    private int current;

    protected override async Task<string?> NextAsync(string? previous, CancellationToken cancellationToken)
    {
        if (previous is null)
            current = 0;

        // The source on air goes on after previous; the ones after it start from their top.
        for (; current < Sources.Count; current++, previous = null)
            if (await Sources[current].GetNextVideoAsync(previous, cancellationToken) is { } next)
                return next;

        return null;
    }

    /// <summary>Stops watching every folder among the sources.</summary>
    public void Dispose()
    {
        foreach (var source in Sources.OfType<IDisposable>())
            source.Dispose();
    }
}
