namespace Streamit.Engine.Sources;

public abstract class LivestreamSource
{
    public abstract IAsyncEnumerable<string> GetVideosAsync(CancellationToken cancellationToken = default);
}