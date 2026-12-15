namespace Streamit.Engine.Sources;

public abstract class LivestreamSource
{
    /// <summary>
    /// The video to play after <paramref name="previous"/>, or null when this pass through the
    /// source is over and it should start from the top. Whatever changed in the source since the
    /// last call is picked up here, so the queue can change while the stream is live.
    /// </summary>
    public abstract Task<string?> GetNextVideoAsync(string? previous, CancellationToken cancellationToken = default);
}
