namespace Streamit.Engine;

/// <summary>
/// What a stream is doing right now, as the viewer and the machine see it. Nulls where nothing has
/// been sent yet, or where the system doesn't say.
/// </summary>
public sealed record StreamStatistics(
    double? BitrateKbps,    // Of what the sender sends out, from its progress output
    double? FrameRate,      // Frames per second the sender puts out, from its progress output
    int? DroppedFrames,     // Frames the sender has dropped so far
    VideoSize? Resolution,  // The size the video is sent at
    double? CpuPercent,     // Streamit's and its ffmpeg processes' share of the machine's CPU
    long? RamBytes,         // Their RAM use
    double? Load);          // The machine's 1-minute load average, where the system reports one
