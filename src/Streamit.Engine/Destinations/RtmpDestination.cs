namespace Streamit.Engine.Destinations;

/// <summary>
/// An RTMP or RTMPS server, such as YouTube or Twitch. The stream key is kept out of logs.
/// </summary>
public record RtmpDestination(string Url, string StreamKey) : LivestreamDestination
{
    public override IEnumerable<string> GetOutputArguments() =>
    [
        "-f", "flv",                            // RTMP carries FLV
        "-flvflags", "no_duration_filesize",    // A live stream has no length to write back at the end
        $"{Url.TrimEnd('/')}/{StreamKey}",      // Server address followed by the stream key
    ];

    public override string Redact(string text) =>
        StreamKey.Length == 0 ? text : text.Replace(StreamKey, "****");

    // Records print every property by default, which would show the key.
    public sealed override string ToString() => $"{GetType().Name} {{ Url = {Url} }}";
}
