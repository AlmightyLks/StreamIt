using System.Text.Json;
using System.Text.Json.Serialization;
using Streamit.Engine.Destinations;

namespace Streamit.Engine;

public enum StreamPlatform
{
    Local,
    YouTube,
    Twitch,
}

/// <summary>
/// What to stream and how, as read from a JSON file or given as options. Every value is optional.
/// Stream keys are not part of it, so the file is safe to share.
/// </summary>
public sealed record StreamConfig
{
    public string? Folder { get; init; }

    [JsonConverter(typeof(JsonStringEnumConverter<StreamPlatform>))]
    public StreamPlatform? Destination { get; init; }

    public int? Port { get; init; }
    public int? Bitrate { get; init; }

    [JsonConverter(typeof(VideoSizeJsonConverter))]
    public VideoSize? Resolution { get; init; }

    public int? Fps { get; init; }
    public string? LogFolder { get; init; }

    /// <summary>
    /// Where videos are converted ahead of time instead of just in time. The stream then sends the
    /// converted copies unchanged.
    /// </summary>
    public string? PrepareFolder { get; init; }

    /// <summary>
    /// Reads a config file. Relative folders in it are relative to the folder the file is in.
    /// Throws <see cref="InvalidDataException"/> when the file isn't a valid config.
    /// </summary>
    public static StreamConfig Load(string path)
    {
        StreamConfig config;
        try
        {
            using var file = File.OpenRead(path);
            config = JsonSerializer.Deserialize(file, StreamConfigJsonContext.Default.StreamConfig)
                ?? throw new InvalidDataException($"{path} holds no settings.");
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"Could not read {path}: {e.Message}", e);
        }

        var home = Path.GetDirectoryName(Path.GetFullPath(path))!;
        return config with
        {
            Folder = Resolve(config.Folder),
            LogFolder = Resolve(config.LogFolder),
            PrepareFolder = Resolve(config.PrepareFolder),
        };

        string? Resolve(string? folder) => string.IsNullOrWhiteSpace(folder) ? null : Path.GetFullPath(folder, home);
    }

    /// <summary>
    /// These values, with <paramref name="fallback"/>'s wherever one is missing.
    /// </summary>
    public StreamConfig Over(StreamConfig fallback) => new()
    {
        Folder = Folder ?? fallback.Folder,
        Destination = Destination ?? fallback.Destination,
        Port = Port ?? fallback.Port,
        Bitrate = Bitrate ?? fallback.Bitrate,
        Resolution = Resolution ?? fallback.Resolution,
        Fps = Fps ?? fallback.Fps,
        LogFolder = LogFolder ?? fallback.LogFolder,
        PrepareFolder = PrepareFolder ?? fallback.PrepareFolder,
    };

    /// <summary>
    /// Why this can't be streamed, or null when it can.
    /// </summary>
    public string? GetProblem() => this switch
    {
        { Folder: null or "" } => "Give a folder of videos, as an argument or as \"folder\" in the config file.",
        { Destination: { } platform } when !Enum.IsDefined(platform) => "The destination must be local, youtube or twitch.",
        { Port: < 1 or > 65535 } => "The port must be from 1 to 65535.",
        { Bitrate: <= 0 } => "The bitrate must be greater than 0.",
        { Fps: < 1 or > 240 } => "The frame rate must be from 1 to 240.",
        { Bitrate: null } when Resolution is not null || Fps is not null => "Resolution and frame rate need a bitrate, because they re-encode the video.",
        { Folder: { } folder, PrepareFolder: { } prepare } when GetPrepareFolderProblem(folder, prepare) is { } problem => problem,
        _ => null,
    };

    /// <summary>
    /// Why videos can't be converted into <paramref name="prepareFolder"/> ahead of a stream from
    /// <paramref name="folder"/>, or null when the folder is fine.
    /// </summary>
    public static string? GetPrepareFolderProblem(string? folder, string? prepareFolder) =>
        folder is { } f && prepareFolder is { } p && p.Length > 0 && (Holds(f, p) || Holds(p, f))
            ? "The prepare folder must not hold the video folder or be inside it, or converted videos would be converted again."
            : null;

    /// <summary>Whether <paramref name="outer"/> is <paramref name="inner"/> or holds it.</summary>
    private static bool Holds(string outer, string inner)
    {
        var outerParts = Parts(outer);
        var innerParts = Parts(inner);
        return innerParts.Length >= outerParts.Length
            && outerParts.SequenceEqual(innerParts.Take(outerParts.Length), StringComparer.OrdinalIgnoreCase);
    }

    // The names between separators, so "/" holds every absolute path and trailing separators don't matter.
    private static string[] Parts(string path) =>
        path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);

    public LivestreamSettings ToSettings() => new()
    {
        VideoBitrateKbps = Bitrate,
        Resolution = Resolution,
        FrameRate = Fps,
    };

    /// <summary>
    /// Picks where to stream. A key given directly decides the platform. Otherwise <see cref="Destination"/> does,
    /// with its key from the environment; without either, the key in the environment does.
    /// </summary>
    /// <exception cref="InvalidDataException">The keys are ambiguous, or the platform's key is missing.</exception>
    public LivestreamDestination CreateDestination(StreamKeys given, StreamKeys environment)
    {
        var platform = Destination;
        var keys = given;
        if (given is { YouTube: null, Twitch: null })
        {
            keys = platform switch
            {
                StreamPlatform.Local => default,
                StreamPlatform.YouTube => new(environment.YouTube ?? throw MissingKey("YouTube"), null),
                StreamPlatform.Twitch => new(null, environment.Twitch ?? throw MissingKey("Twitch")),
                _ => environment,
            };
        }

        return keys switch
        {
            { YouTube: not null, Twitch: not null } => throw new InvalidDataException("Give a stream key for YouTube or for Twitch, not both."),
            { YouTube: { } key } => new YouTubeDestination(key),
            { Twitch: { } key } => new TwitchDestination(key),
            _ => Port is { } port ? new LocalDestination(port) : new LocalDestination(),
        };

        static InvalidDataException MissingKey(string name) => new($"The destination is {name}, but there is no {name} stream key.");
    }
}

/// <summary>
/// Stream keys, per platform. Blank ones count as missing.
/// </summary>
public readonly record struct StreamKeys(string? YouTube, string? Twitch)
{
    public string? YouTube { get; } = Clean(YouTube);
    public string? Twitch { get; } = Clean(Twitch);

    private static string? Clean(string? key) => string.IsNullOrWhiteSpace(key) ? null : key.Trim();

    // A record would print the keys.
    public override string ToString() => nameof(StreamKeys);
}

internal sealed class VideoSizeJsonConverter : JsonConverter<VideoSize?>
{
    public override VideoSize? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && VideoSize.TryParse(reader.GetString(), out var size)
            ? size
            : throw new JsonException("\"resolution\" must be WIDTHxHEIGHT with even numbers, like \"1920x1080\".");

    public override void Write(Utf8JsonWriter writer, VideoSize? value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value?.ToString());
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(StreamConfig))]
internal sealed partial class StreamConfigJsonContext : JsonSerializerContext;
