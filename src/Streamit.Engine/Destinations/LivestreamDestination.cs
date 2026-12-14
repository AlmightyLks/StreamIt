namespace Streamit.Engine.Destinations;

public abstract record LivestreamDestination
{
    public abstract IEnumerable<string> GetOutputArguments();

    /// <summary>
    /// Masks secrets, such as a stream key, in text that is about to be logged.
    /// </summary>
    public virtual string Redact(string text) => text;
}
