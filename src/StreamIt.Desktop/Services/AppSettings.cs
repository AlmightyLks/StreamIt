using System.Text.Json;
using System.Text.Json.Serialization;
using StreamIt.Engine.Twitch;
using StreamIt.Engine.YouTube;

namespace StreamIt.Desktop.Services;

/// <summary>
/// The app's configuration: everything the user sets up, in one format shared by the backend
/// profile store and the JSON export. Window geometry lives in a separate file; stream keys and
/// sign-in tokens are never here unless an export explicitly includes them.
/// </summary>
public sealed record AppSettings
{
    public string? Destination { get; init; }
    /// <summary>The single video folder of older versions; read once into <see cref="Sources"/>.</summary>
    public string? Folder { get; init; }

    /// <summary>The folders the playlist draws from, whether each is ticked, and what is left out of it.</summary>
    public SavedSource[]? Sources { get; init; }

    /// <summary>The videos' play order. Each entry names its source by index and the video's id
    /// within it — a file name for folder sources, a video id for YouTube ones. This keeps the
    /// order portable: move the sources and the order follows. A source index of -1 means the
    /// id is a full path or URL (legacy format or a video added by hand).</summary>
    [JsonConverter(typeof(VideoOrderEntryArrayConverter))]
    public VideoOrderEntry[]? VideoOrder { get; init; }
    public bool? SendUnchanged { get; init; }
    public string? Resolution { get; init; }
    public string? CustomResolution { get; init; }
    public int? FrameRate { get; init; }
    public int? BitrateKbps { get; init; }
    public int? Volume { get; init; }
    /// <summary>Whether going live picks up where the last stream left off.</summary>
    public bool? Resume { get; init; }
    public bool? ConvertAhead { get; init; }

    /// <summary>The folder videos processed ahead of time go to; null for the default inside StreamIt's data folder.</summary>
    public string? ProcessedFolder { get; init; }

    /// <summary>Whether log files are written; off by default.</summary>
    public bool? LoggingEnabled { get; init; }

    /// <summary>The yt-dlp program YouTube sources are read with, when picked by hand rather than found on the PATH.</summary>
    public string? YtDlp { get; init; }

    /// <summary>The Twitch title template, with {video} and {source} in it.</summary>
    public string? TwitchTitle { get; init; }
    public bool? TwitchChangeTitle { get; init; }
    public bool? TwitchChangeCategory { get; init; }

    /// <summary>Whether a YouTube video takes the game YouTube lists for it; it does unless turned off.</summary>
    public bool? TwitchYouTubeGames { get; init; }

    /// <summary>The Twitch category for videos nothing else gives one; Always On when not set.</summary>
    public TwitchCategory? TwitchFallback { get; init; }

    /// <summary>Videos with a Twitch category of their own; a null category gives the fallback on purpose.</summary>
    public Dictionary<string, TwitchCategory?>? TwitchVideoCategories { get; init; }

    /// <summary>Secrets for an export that explicitly included them; always null in the backend store.</summary>
    public ExportSecrets? Secrets { get; init; }

    private static readonly string Path = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "streamit", "desktop-settings.json");

    /// <summary>The saved settings, or null when there are none yet.</summary>
    public static AppSettings? Load()
    {
        try
        {
            using var file = File.OpenRead(Path);
            return JsonSerializer.Deserialize(file, AppSettingsJsonContext.Default.AppSettings);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Saves the settings; a failure to save is quiet, the app works without them.</summary>
    public void Save()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            using var file = File.Create(Path);
            JsonSerializer.Serialize(file, this, AppSettingsJsonContext.Default.AppSettings);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>
/// One saved source: its folder, or its YouTube link with how it plays and its title; whether it is
/// ticked; the videos excluded from it; and whether it updates by itself, which it does unless turned off.
/// </summary>
public sealed record SavedSource(
    string? Folder,
    bool Enabled,
    string[] Excluded,
    string? YouTube = null,
    [property: JsonConverter(typeof(JsonStringEnumConverter<YouTubeMode>))] YouTubeMode? Mode = null,
    string? Title = null,
    [property: JsonConverter(typeof(JsonStringEnumConverter<YouTubeTabs>))] YouTubeTabs? Tabs = null,
    bool? AutoUpdate = null);

/// <summary>
/// One entry in the saved play order: which source the video belongs to, and its id within that
/// source. A source index of -1 means <see cref="Id"/> is a full path or URL — the legacy format
/// or a video that was added by hand rather than from a source.
/// </summary>
public sealed record VideoOrderEntry(int Source, string Id);

/// <summary>
/// Reads the play order in either format: the current one (objects with source and id) and the
/// legacy one (a flat array of full paths or URLs, mapped to source -1).
/// </summary>
public sealed class VideoOrderEntryArrayConverter : JsonConverter<VideoOrderEntry[]?>
{
    public override VideoOrderEntry[]? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return null;

        if (reader.TokenType != JsonTokenType.StartArray)
            throw new JsonException("Expected an array for videoOrder.");

        var entries = new List<VideoOrderEntry>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType == JsonTokenType.String)
            {
                // Legacy format: a full path or URL.
                entries.Add(new VideoOrderEntry(-1, reader.GetString()!));
            }
            else if (reader.TokenType == JsonTokenType.StartObject)
            {
                var source = -1;
                string? id = null;
                while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                {
                    if (reader.TokenType != JsonTokenType.PropertyName)
                        continue;
                    var property = reader.GetString();
                    reader.Read();
                    if (property == "source" && reader.TokenType == JsonTokenType.Number)
                        source = reader.GetInt32();
                    else if (property == "id" && reader.TokenType == JsonTokenType.String)
                        id = reader.GetString();
                }
                if (id is not null)
                    entries.Add(new VideoOrderEntry(source, id));
            }
            else
            {
                reader.Skip();
            }
        }
        return entries.ToArray();
    }

    public override void Write(Utf8JsonWriter writer, VideoOrderEntry[]? value, JsonSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteStartArray();
        foreach (var entry in value)
        {
            writer.WriteStartObject();
            writer.WriteNumber("source", entry.Source);
            writer.WriteString("id", entry.Id);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true, IgnoreReadOnlyProperties = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(ExportSecrets))]
[JsonSerializable(typeof(PlayedVideo[]))]
[JsonSerializable(typeof(CachedSource))]
internal sealed partial class AppSettingsJsonContext : JsonSerializerContext;
