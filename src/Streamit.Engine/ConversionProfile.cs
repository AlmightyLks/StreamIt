namespace Streamit.Engine;

/// <summary>
/// The format converted videos get: one size and frame rate for every video, at one bitrate.
/// </summary>
public sealed record ConversionProfile(VideoSize Resolution, int FrameRate, int BitrateKbps);
