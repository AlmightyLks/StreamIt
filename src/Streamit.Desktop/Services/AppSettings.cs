using System.Text.Json;
using System.Text.Json.Serialization;
using Streamit.Engine.Twitch;
using Streamit.Engine.YouTube;

namespace Streamit.Desktop.Services;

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

    /// <summary>The videos' play order as paths, so a hand-arranged playlist survives restarts.
    /// Videos not listed (new since the save) join at the end; listed ones gone from disk are skipped.</summary>
    public string[]? VideoOrder { get; init; }
    public bool? SendUnchanged { get; init; }
    public string? Resolution { get; init; }
    public string? CustomResolution { get; init; }
    public int? FrameRate { get; init; }
    public int? BitrateKbps { get; init; }
    public int? Volume { get; init; }
    /// <summary>Whether going live picks up where the last stream left off.</summary>
    public bool? Resume { get; init; }
    public bool? ConvertAhead { get; init; }

    /// <summary>The folder videos processed ahead of time go to; null for the default inside Streamit's data folder.</summary>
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

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true, IgnoreReadOnlyProperties = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(ExportSecrets))]
[JsonSerializable(typeof(PlayedVideo[]))]
[JsonSerializable(typeof(CachedSource))]
internal sealed partial class AppSettingsJsonContext : JsonSerializerContext;
