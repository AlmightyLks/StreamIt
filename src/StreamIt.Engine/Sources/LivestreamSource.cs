using System.Collections.Immutable;

namespace StreamIt.Engine.Sources;

/// <summary>
/// Where the stream's videos come from. Videos can be excluded from a source, so it skips them
/// while it plays and plays them again once they are included.
/// </summary>
public abstract class LivestreamSource
{
    private ImmutableHashSet<string> _excluded = ImmutableHashSet.Create<string>(StringComparer.Ordinal);

    /// <summary>The videos this source skips, as of now.</summary>
    public IReadOnlySet<string> Excluded => _excluded;

    /// <summary>Skips a video from now on; true when it wasn't excluded yet.</summary>
    public bool Exclude(string video) => ImmutableInterlocked.Update(ref _excluded, set => set.Add(video));

    /// <summary>Plays an excluded video again; true when it was excluded.</summary>
    public bool Include(string video) => ImmutableInterlocked.Update(ref _excluded, set => set.Remove(video));

    /// <summary>
    /// The video to play after <paramref name="previous"/>, leaving excluded ones out, or null when
    /// this pass through the source is over and it should start from the top. Whatever changed in
    /// the source since the last call is picked up here, so the queue can change while the stream
    /// is live.
    /// </summary>
    public async Task<string?> GetNextVideoAsync(string? previous = null, CancellationToken cancellationToken = default)
    {
        // Each excluded video is stepped over; the pass ends at the source's end like any other.
        var next = await NextAsync(previous, cancellationToken);
        while (next is not null && _excluded.Contains(next))
            next = await NextAsync(next, cancellationToken);

        return next;
    }

    /// <summary>
    /// The video after <paramref name="previous"/>, excluded or not, or null at the end of a pass.
    /// </summary>
    protected abstract Task<string?> NextAsync(string? previous, CancellationToken cancellationToken);
}
