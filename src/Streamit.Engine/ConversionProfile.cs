namespace Streamit.Engine;

/// <summary>
/// The format converted videos get: one size and frame rate for every video, at one bitrate.
/// </summary>
public sealed record ConversionProfile(VideoSize Resolution, int FrameRate, int BitrateKbps)
{
    /// <summary>Which encoder converts: the CPU's x264 by default, or the GPU's when one is set.</summary>
    public VideoEncoder Encoder { get; init; } = VideoEncoder.Software;
}
