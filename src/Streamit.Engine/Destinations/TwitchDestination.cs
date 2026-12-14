namespace Streamit.Engine.Destinations;

/// <summary>
/// Twitch over RTMP, to the nearest ingest server. The stream key is in the Creator Dashboard, under Settings, Stream.
/// </summary>
public sealed record TwitchDestination(string StreamKey) : RtmpDestination(IngestUrl, StreamKey)
{
    public const string IngestUrl = "rtmp://live.twitch.tv/app";
}
