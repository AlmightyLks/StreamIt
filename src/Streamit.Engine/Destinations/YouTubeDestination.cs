namespace Streamit.Engine.Destinations;

/// <summary>
/// YouTube Live over encrypted RTMPS. The stream key is in YouTube Studio, under Go live.
/// </summary>
public sealed record YouTubeDestination(string StreamKey) : RtmpDestination(IngestUrl, StreamKey)
{
    public const string IngestUrl = "rtmps://a.rtmps.youtube.com:443/live2";
}
