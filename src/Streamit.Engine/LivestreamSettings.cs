namespace Streamit.Engine;

public class LivestreamSettings
{
    /// <summary>
    /// Video bitrate in kbit/s. When set, the video is re-encoded live at this bitrate;
    /// when null, the files' own video is copied unchanged.
    /// </summary>
    public int? VideoBitrateKbps { get; set; }
}
