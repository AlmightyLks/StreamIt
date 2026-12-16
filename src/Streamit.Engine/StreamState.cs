namespace Streamit.Engine;

/// <summary>What a stream is doing right now.</summary>
public enum StreamState
{
    /// <summary>Not running: not started, or ended.</summary>
    Stopped,

    /// <summary>Getting the first video ready and connecting; nothing has gone out yet.</summary>
    Connecting,

    /// <summary>Sending.</summary>
    Live,

    /// <summary>Nothing goes out, because the video to send hasn't arrived.</summary>
    WaitingForVideo,

    /// <summary>Nothing goes out, though there is video to send.</summary>
    Halted,

    /// <summary>The stream failed, and is being started again.</summary>
    Reconnecting,
}
