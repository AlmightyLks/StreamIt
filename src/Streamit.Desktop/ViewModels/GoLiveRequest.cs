using Streamit.Engine;
using Streamit.Engine.Sources;

namespace Streamit.Desktop.ViewModels;

/// <summary>
/// Everything the stream needs, once the setup view has checked it.
/// </summary>
/// <param name="Playlist">The videos to play, already converted and shuffled when asked.</param>
/// <param name="Settings">The video quality to stream at.</param>
/// <param name="Destination">Which platform to stream to.</param>
/// <param name="StreamKey">The platform's stream key; empty for a local stream.</param>
/// <param name="Converted">Whether the playlist holds converted copies rather than the source videos.</param>
public sealed record GoLiveRequest(
    Playlist Playlist,
    LivestreamSettings Settings,
    StreamDestination Destination,
    string StreamKey,
    bool Converted);
