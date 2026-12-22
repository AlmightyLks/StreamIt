using System.Text.Json;
using System.Text.Json.Serialization;
using StreamIt.Engine.Destinations;
using StreamIt.Engine.Sources;
using StreamIt.Engine.Twitch;
using StreamIt.Engine.YouTube;

namespace StreamIt.Engine;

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
    /// <summary>A folder of videos to stream. More can be given as <see cref="Folders"/>.</summary>
    public string? Folder { get; init; }

    /// <summary>Folders of videos to stream, played one after another, after <see cref="Folder"/>.</summary>
    public string[]? Folders { get; init; }

    /// <summary>Videos inside the folders to leave out of the stream.</summary>
    public string[]? Exclude { get; init; }

    /// <summary>YouTube channels, playlists or videos to stream, played after the folders.</summary>
    public string[]? YouTube { get; init; }

    /// <summary>Whether YouTube videos are downloaded first or streamed straight from YouTube. Default: download.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<YouTubeMode>))]
    public YouTubeMode? YouTubeMode { get; init; }

    /// <summary>The yt-dlp program YouTube is read with; one on the PATH when not given.</summary>
    public string? YtDlp { get; init; }

    /// <summary>Whether any folder or YouTube link is given, which together say what to stream.</summary>
    [JsonIgnore]
    private bool HasSources => AllFolders.Count > 0 || YouTube is { Length: > 0 };

    /// <summary>Every folder to stream, in play order: <see cref="Folder"/>, then <see cref="Folders"/>.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> AllFolders => [.. string.IsNullOrEmpty(Folder) ? [] : new[] { Folder }, .. Folders ?? []];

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

    /// <summary>What to set as the Twitch channel's title and category for each video.</summary>
    public TwitchConfig? Twitch { get; init; }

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
        try
        {
            return config with
            {
                Folder = Resolve(config.Folder),
                Folders = config.Folders?.Select(Resolve).OfType<string>().ToArray(),
                Exclude = config.Exclude?.Select(Resolve).OfType<string>().ToArray(),
                YtDlp = config.YtDlp is { } ytDlp && ytDlp.IndexOfAny(['/', '\\']) >= 0 ? Resolve(ytDlp) : config.YtDlp,
                LogFolder = Resolve(config.LogFolder),
                PrepareFolder = Resolve(config.PrepareFolder),
                Twitch = config.Twitch is { Categories: { } categories } twitch
                    ? twitch with { Categories = categories.ToDictionary(pair => IsLink(pair.Key) ? pair.Key : Path.GetFullPath(pair.Key, home), pair => pair.Value) }
                    : config.Twitch,
            };
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new InvalidDataException($"Could not resolve paths in {path}: {e.Message}", e);
        }

        static bool IsLink(string key) => Uri.TryCreate(key, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

        string? Resolve(string? folder) => string.IsNullOrWhiteSpace(folder) ? null : Path.GetFullPath(folder, home);
    }

    /// <summary>
    /// Writes this config as a JSON file. Stream keys are not part of the config, so the file is safe to share.
    /// </summary>
    public void Save(string path) =>
        File.WriteAllText(path, JsonSerializer.Serialize(this, StreamConfigJsonContext.Default.StreamConfig));

    /// <summary>
    /// These values, with <paramref name="fallback"/>'s wherever one is missing.
    /// </summary>
    /// <remarks>Folders and YouTube links count as one value: any given here replace all of the fallback's.</remarks>
    public StreamConfig Over(StreamConfig fallback) => new()
    {
        Folder = HasSources ? Folder : fallback.Folder,
        Folders = HasSources ? Folders : fallback.Folders,
        YouTube = HasSources ? YouTube : fallback.YouTube,
        YouTubeMode = YouTubeMode ?? fallback.YouTubeMode,
        YtDlp = YtDlp ?? fallback.YtDlp,
        Exclude = Exclude ?? fallback.Exclude,
        Destination = Destination ?? fallback.Destination,
        Port = Port ?? fallback.Port,
        Bitrate = Bitrate ?? fallback.Bitrate,
        Resolution = Resolution ?? fallback.Resolution,
        Fps = Fps ?? fallback.Fps,
        LogFolder = LogFolder ?? fallback.LogFolder,
        PrepareFolder = PrepareFolder ?? fallback.PrepareFolder,
        Twitch = Twitch?.Over(fallback.Twitch) ?? fallback.Twitch,
    };

    /// <summary>
    /// Why this can't be streamed, or null when it can.
    /// </summary>
    public string? GetProblem() => this switch
    {
        { HasSources: false } => "Give a folder of videos or a YouTube link, as an argument or as \"folder\" or \"youTube\" in the config file.",
        { YouTube: { } links } when links.FirstOrDefault(link => !Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) is { } bad =>
            $"{bad} is not a web link; give YouTube channels, playlists and videos as their https:// links.",
        { YouTubeMode: { } mode } when !Enum.IsDefined(mode) => "The YouTube mode must be download or stream.",
        { PrepareFolder: not null, YouTubeMode: StreamIt.Engine.YouTube.YouTubeMode.Stream, YouTube.Length: > 0 } =>
            "Videos streamed straight from YouTube can't be processed ahead; download them instead, or leave out the prepare folder.",
        { Destination: { } platform } when !Enum.IsDefined(platform) => "The destination must be local, youtube or twitch.",
        { Port: < 1 or > 65535 } => "The port must be from 1 to 65535.",
        { Bitrate: <= 0 } => "The bitrate must be greater than 0.",
        { Fps: < 1 or > 240 } => "The frame rate must be from 1 to 240.",
        { Bitrate: null } when Resolution is not null || Fps is not null => "Resolution and frame rate need a bitrate, because they re-encode the video.",
        { PrepareFolder: { } prepare } when AllFolders.Select(folder => GetPrepareFolderProblem(folder, prepare)).OfType<string>().FirstOrDefault() is { } problem => problem,
        { Exclude: { } exclude } when exclude.FirstOrDefault(video => !AllFolders.Any(folder => Holds(folder, video))) is { } stray =>
            $"{stray} is not inside any of the folders, so it can't be excluded.",
        _ => null,
    };

    /// <summary>
    /// One source per folder, each leaving out the excluded videos inside it, in play order.
    /// </summary>
    public IReadOnlyList<FolderSource> CreateSources()
    {
        // Full paths without a trailing separator, so an excluded path is spelled as the source lists it.
        var sources = AllFolders.Select(folder => new FolderSource(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)))).ToArray();
        foreach (var video in (Exclude ?? []).Select(Path.GetFullPath))
            sources.FirstOrDefault(source => Holds(source.Path, video))?.Exclude(video);
        return sources;
    }

    /// <summary>
    /// Why videos can't be converted into <paramref name="prepareFolder"/> ahead of a stream from
    /// <paramref name="folder"/>, or null when the folder is fine.
    /// </summary>
    public static string? GetPrepareFolderProblem(string? folder, string? prepareFolder) =>
        folder is { } f && prepareFolder is { } p && p.Length > 0 && (Holds(f, p) || Holds(p, f))
            ? "The prepare folder must not hold the video folder or be inside it, or processed videos would be processed again."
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
    AllowTrailingCommas = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(StreamConfig))]
internal sealed partial class StreamConfigJsonContext : JsonSerializerContext;
