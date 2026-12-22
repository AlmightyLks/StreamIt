namespace StreamIt.Engine;

/// <summary>
/// What a stream is doing right now, as the viewer and the machine see it. Nulls where nothing has
/// been sent yet, or where the system doesn't say.
/// </summary>
public sealed record StreamStatistics(
    double? BitrateKbps,    // Of what the sender sent out over the last few seconds
    double? FrameRate,      // Frames per second the sender put out over the last few seconds
    int? DroppedFrames,     // Frames the sender has dropped so far
    VideoSize? Resolution,  // The size the video is sent at
    double? CpuPercent,     // StreamIt's and its ffmpeg processes' share of the machine's CPU
    long? RamBytes);        // Their RAM use
