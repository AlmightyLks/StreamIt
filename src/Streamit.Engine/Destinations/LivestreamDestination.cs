namespace Streamit.Engine.Destinations;

public abstract record LivestreamDestination
{
    public abstract IEnumerable<string> GetOutputArguments();
}