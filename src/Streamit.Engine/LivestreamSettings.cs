namespace Streamit.Engine;

public class LivestreamSettings
{
    /// <summary>
    /// Video bitrate in kbit/s. When set, the video is re-encoded live at this bitrate;
    /// when null, the files' own video is copied unchanged.
    /// </summary>
    public int? VideoBitrateKbps { get; set; }

    /// <summary>
    /// Output size when re-encoding. Every video is scaled to fit, keeping its shape, with black bars
    /// where it doesn't fill the picture. When null, the stream takes the first video's size.
    /// </summary>
    public VideoSize? Resolution { get; set; }

    /// <summary>
    /// Output frames per second when re-encoding, dropping or repeating frames to match.
    /// When null, the stream takes the first video's frame rate.
    /// </summary>
    public int? FrameRate { get; set; }

    /// <summary>
    /// Which encoder re-encodes the video: the CPU's x264 by default, or the GPU's when one is
    /// set. Used only while <see cref="VideoBitrateKbps"/> is set.
    /// </summary>
    public VideoEncoder Encoder { get; set; } = VideoEncoder.Software;

    /// <summary>
    /// How loud the stream's sound is, from 0 (silent) to 100 (as the videos are). At 100 the sound
    /// is passed through unchanged; below it, it is turned down and encoded again.
    /// </summary>
    public int VolumePercent { get; set; } = 100;
}
