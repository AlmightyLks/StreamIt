using System.Text.Json;
using System.Text.Json.Serialization;
using Streamit.Engine.Twitch;

namespace Streamit.Desktop.Services;

/// <summary>
/// What an exported configuration file holds: the setup, and only when the user explicitly asks,
/// the secrets. The secrets are the stream key for the chosen destination and the Twitch sign-in;
/// without them the file is safe to share.
/// </summary>
public sealed record ConfigExport(
    string? Destination,
    SavedSource[]? Sources,
    string[]? VideoOrder,
    bool? SendUnchanged,
    string? Resolution,
    string? CustomResolution,
    int? FrameRate,
    int? BitrateKbps,
    int? Volume,
    bool? Resume,
    bool? ConvertAhead,
    string? ProcessedFolder,
    bool? LoggingEnabled,
    string? YtDlp,
    string? TwitchTitle,
    bool? TwitchChangeTitle,
    bool? TwitchChangeCategory,
    bool? TwitchYouTubeGames,
    TwitchCategory? TwitchFallback,
    Dictionary<string, TwitchCategory?>? TwitchVideoCategories,
    ExportSecrets? Secrets);

/// <summary>The secrets an export can carry, only when the user ticked the warning.</summary>
public sealed record ExportSecrets(
    string? StreamKey,
    TwitchSignIn? TwitchSignIn);

/// <summary>The choices in the export dialog.</summary>
public sealed record ExportOptions(bool IncludeSecrets);

/// <summary>Builds an export from the current setup, with secrets only when asked.</summary>
public static class ConfigExporter
{
    /// <summary>
    /// The current setup as an export. When <paramref name="includeSecrets"/> is true, the stream
    /// key and Twitch sign-in are read from the credential store and included; the caller must have
    /// warned the user first.
    /// </summary>
    public static async Task<ConfigExport> CreateAsync(
        AppSettings settings,
        Keychain keychain,
        ITwitchSignInStore twitchStore,
        bool includeSecrets,
        CancellationToken ct = default)
    {
        ExportSecrets? secrets = null;
        if (includeSecrets)
        {
            var streamKey = settings.Destination is { } destination
                ? await keychain.GetAsync(destination, ct)
                : null;
            var twitchSignIn = await twitchStore.LoadAsync(ct);
            secrets = new ExportSecrets(streamKey, twitchSignIn);
        }

        return new ConfigExport(
            settings.Destination,
            settings.Sources,
            settings.VideoOrder,
            settings.SendUnchanged,
            settings.Resolution,
            settings.CustomResolution,
            settings.FrameRate,
            settings.BitrateKbps,
            settings.Volume,
            settings.Resume,
            settings.ConvertAhead,
            settings.ProcessedFolder,
            settings.LoggingEnabled,
            settings.YtDlp,
            settings.TwitchTitle,
            settings.TwitchChangeTitle,
            settings.TwitchChangeCategory,
            settings.TwitchYouTubeGames,
            settings.TwitchFallback,
            settings.TwitchVideoCategories,
            secrets);
    }

    /// <summary>Writes an export to a file.</summary>
    public static void Write(ConfigExport export, string path)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        using var file = File.Create(path);
        JsonSerializer.Serialize(file, export, ConfigExportJsonContext.Default.ConfigExport);
    }

    /// <summary>Reads an export from a file. Throws when the file isn't valid.</summary>
    public static ConfigExport Read(string path)
    {
        using var file = File.OpenRead(path);
        return JsonSerializer.Deserialize(file, ConfigExportJsonContext.Default.ConfigExport)
            ?? throw new InvalidDataException("The file is not a valid configuration export.");
    }

    /// <summary>Converts an export back into settings the app can apply.</summary>
    public static AppSettings ToAppSettings(ConfigExport export) => new()
    {
        Destination = export.Destination,
        Sources = export.Sources,
        VideoOrder = export.VideoOrder,
        SendUnchanged = export.SendUnchanged,
        Resolution = export.Resolution,
        CustomResolution = export.CustomResolution,
        FrameRate = export.FrameRate,
        BitrateKbps = export.BitrateKbps,
        Volume = export.Volume,
        Resume = export.Resume,
        ConvertAhead = export.ConvertAhead,
        ProcessedFolder = export.ProcessedFolder,
        LoggingEnabled = export.LoggingEnabled,
        YtDlp = export.YtDlp,
        TwitchTitle = export.TwitchTitle,
        TwitchChangeTitle = export.TwitchChangeTitle,
        TwitchChangeCategory = export.TwitchChangeCategory,
        TwitchYouTubeGames = export.TwitchYouTubeGames,
        TwitchFallback = export.TwitchFallback,
        TwitchVideoCategories = export.TwitchVideoCategories,
    };
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true, IgnoreReadOnlyProperties = true)]
[JsonSerializable(typeof(ConfigExport))]
[JsonSerializable(typeof(ExportSecrets))]
internal sealed partial class ConfigExportJsonContext : JsonSerializerContext;
