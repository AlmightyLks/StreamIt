using System.Text.Json.Serialization;

namespace StreamIt.Engine.Control;

/// <summary>What a running stream says about itself when asked from outside.</summary>
public sealed record StreamStatus
{
    /// <summary>Null while the videos are still being got ready, before the stream starts.</summary>
    public StreamState? State { get; init; }

    /// <summary>Where the stream goes, without its key.</summary>
    public required string Destination { get; init; }

    /// <summary>Since the stream started.</summary>
    public TimeSpan? Uptime { get; init; }

    public string? NowPlaying { get; init; }
    public TimeSpan? Position { get; init; }
    public TimeSpan? Length { get; init; }
    public string? Next { get; init; }
    public double? BitrateKbps { get; init; }
    public double? FrameRate { get; init; }
    public int? DroppedFrames { get; init; }

    /// <summary>Whether a video streamed from YouTube arrives slower than it is sent.</summary>
    public bool IsDownloadTooSlow { get; init; }

    /// <summary>The Twitch title last set; null when Twitch isn't followed or nothing was set yet.</summary>
    public string? TwitchTitle { get; init; }

    /// <summary>The Twitch category last set.</summary>
    public string? TwitchCategory { get; init; }

    /// <summary>What keeps the Twitch title or category from following the stream, if anything.</summary>
    public string? TwitchProblem { get; init; }
}

/// <summary>The answer to a command: what went wrong, if anything, and the status when that was asked for.</summary>
public sealed record ControlReply(string? Error = null, StreamStatus? Status = null);

[JsonSourceGenerationOptions(UseStringEnumConverter = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ControlReply))]
internal sealed partial class ControlJsonContext : JsonSerializerContext;
