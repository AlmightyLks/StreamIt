using System.Text.Json;
using System.Text.Json.Serialization;
using Streamit.Engine.Twitch;
using Streamit.Engine.YouTube;

namespace Streamit.Engine;

/// <summary>
/// Reads a configuration exported by the desktop app. The desktop and the CLI use different
/// formats — the desktop's holds everything its GUI edits, the CLI's only what a server needs —
/// so this converts one into the other. Fields the CLI has no use for (volume, resume, video
/// order, logging) are dropped; secrets, when present, are handed back separately.
/// </summary>
public static class DesktopConfigImport
{
    /// <summary>The result of reading a desktop export: the CLI config and any secrets it carried.</summary>
    public sealed record Result(StreamConfig Config, string? StreamKey, TwitchSignIn? TwitchSignIn);

    /// <summary>
    /// Reads a config file in either format: the desktop's export or the CLI's own. Detects which
    /// by looking for the desktop's sources array. Secrets are only present in a desktop export
    /// that included them; the CLI's own format never carries any.
    /// </summary>
    public static Result LoadAuto(string path)
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"Could not read {path}: {e.Message}", e);
        }

        return HasSourcesProperty(bytes)
            ? LoadDesktop(bytes, path)
            : new Result(StreamConfig.Load(path), null, null);
    }

    /// <summary>Whether a JSON file holds the desktop's format rather than the CLI's own.</summary>
    public static bool IsDesktopFormat(string path)
    {
        try
        {
            return HasSourcesProperty(File.ReadAllBytes(path));
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Scans the JSON for a root-level "sources" array without parsing the whole document.
    /// The desktop format always has one; the CLI's never does.
    /// </summary>
    private static bool HasSourcesProperty(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json, isFinalBlock: true, state: default);
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                return false;

            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                    return false;
                if (reader.TokenType != JsonTokenType.PropertyName)
                    continue;

                var isSources = reader.ValueTextEquals("sources"u8);
                if (!reader.Read())
                    return false;

                if (isSources)
                    return reader.TokenType == JsonTokenType.StartArray;

                // Skip the value of any other property.
                reader.Skip();
            }
            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Reads a desktop export from a file. Relative paths resolve against the file's folder.</summary>
    public static Result Load(string path)
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"Could not read {path}: {e.Message}", e);
        }
        return LoadDesktop(bytes, path);
    }

    private static Result LoadDesktop(byte[] bytes, string path)
    {
        DesktopConfigDto dto;
        try
        {
            dto = JsonSerializer.Deserialize(bytes, DesktopConfigJsonContext.Default.DesktopConfigDto)
                ?? throw new InvalidDataException($"{path} holds no settings.");
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"Could not read {path}: {e.Message}", e);
        }

        var home = Path.GetDirectoryName(Path.GetFullPath(path))!;
        return new Result(ToStreamConfig(dto, home), dto.Secrets?.StreamKey, dto.Secrets?.TwitchSignIn);
    }

    private static StreamConfig ToStreamConfig(DesktopConfigDto dto, string home)
    {
        string? Resolve(string? path) =>
            string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path, home);

        var folders = new List<string>();
        var youTube = new List<string>();
        var exclude = new List<string>();
        YouTubeMode? youTubeMode = null;

        foreach (var source in dto.Sources ?? [])
        {
            if (!source.Enabled)
                continue;
            if (Resolve(source.Folder) is { } folder)
                folders.Add(folder);
            if (source.YouTube is { } link)
            {
                youTube.Add(link);
                youTubeMode ??= source.Mode;
            }
            if (source.Excluded is { } excluded)
                foreach (var path in excluded)
                    if (Resolve(path) is { } resolved)
                        exclude.Add(resolved);
        }

        // Sent unchanged means no re-encode: no bitrate, resolution or frame rate is given.
        var unchanged = dto.SendUnchanged == true;
        VideoSize? resolution = null;
        if (!unchanged)
        {
            var text = dto.Resolution == "custom" ? dto.CustomResolution : dto.Resolution;
            if (text is not null && VideoSize.TryParse(text, out var parsed))
                resolution = parsed;
        }

        TwitchConfig? twitch = null;
        if (dto.TwitchChangeTitle == true || dto.TwitchChangeCategory == true || dto.TwitchVideoCategories is { Count: > 0 })
        {
            Dictionary<string, string>? categories = null;
            if (dto.TwitchChangeCategory == true && dto.TwitchVideoCategories is { } videoCategories)
            {
                categories = new Dictionary<string, string>(videoCategories.Count);
                foreach (var (path, category) in videoCategories)
                    categories[Resolve(path) ?? path] = category?.Name ?? TwitchConfig.Fallback;
            }

            twitch = new TwitchConfig
            {
                Title = dto.TwitchChangeTitle == true ? dto.TwitchTitle : null,
                Category = dto.TwitchChangeCategory == true ? dto.TwitchFallback?.Name : null,
                Categories = categories,
                YouTubeGames = dto.TwitchYouTubeGames,
            };
        }

        return new StreamConfig
        {
            Folders = folders.Count > 0 ? [.. folders] : null,
            YouTube = youTube.Count > 0 ? [.. youTube] : null,
            YouTubeMode = youTubeMode,
            Exclude = exclude.Count > 0 ? [.. exclude] : null,
            Destination = Enum.TryParse<StreamPlatform>(dto.Destination, ignoreCase: true, out var platform) ? platform : null,
            Bitrate = unchanged ? null : dto.BitrateKbps,
            Resolution = resolution,
            Fps = unchanged ? null : dto.FrameRate,
            PrepareFolder = dto.ConvertAhead == true ? Resolve(dto.ProcessedFolder) : null,
            YtDlp = Resolve(dto.YtDlp),
            Twitch = twitch,
        };
    }

    // The desktop's JSON shape, mirrored here so the CLI can read it without referencing the desktop assembly.
    // Only the fields the CLI reads are kept; the rest are ignored during deserialization.
    internal sealed record DesktopConfigDto(
        string? Destination,
        DesktopSourceDto[]? Sources,
        bool? SendUnchanged,
        string? Resolution,
        string? CustomResolution,
        int? FrameRate,
        int? BitrateKbps,
        bool? ConvertAhead,
        string? ProcessedFolder,
        string? YtDlp,
        string? TwitchTitle,
        bool? TwitchChangeTitle,
        bool? TwitchChangeCategory,
        bool? TwitchYouTubeGames,
        TwitchCategory? TwitchFallback,
        Dictionary<string, TwitchCategory?>? TwitchVideoCategories,
        DesktopSecretsDto? Secrets);

    internal sealed record DesktopSourceDto(
        string? Folder,
        bool Enabled,
        string[]? Excluded,
        string? YouTube = null,
        [property: JsonConverter(typeof(JsonStringEnumConverter<YouTubeMode>))] YouTubeMode? Mode = null);

    internal sealed record DesktopSecretsDto(string? StreamKey, TwitchSignIn? TwitchSignIn);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(DesktopConfigImport.DesktopConfigDto))]
internal sealed partial class DesktopConfigJsonContext : JsonSerializerContext;
