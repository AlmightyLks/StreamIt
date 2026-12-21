using System.Text.Json;
using Streamit.Engine.Twitch;

namespace Streamit.Desktop.Services;

/// <summary>The secrets an export can carry, only when the user ticked the warning.</summary>
public sealed record ExportSecrets(
    string? StreamKey,
    TwitchSignIn? TwitchSignIn);

/// <summary>The choices in the export dialog.</summary>
public sealed record ExportOptions(bool IncludeSecrets);

/// <summary>
/// Reads and writes configuration files in the shared <see cref="AppSettings"/> format. The same
/// shape is used by the backend profile store and by exports; an export additionally carries
/// <see cref="AppSettings.Secrets"/> when the user explicitly included them.
/// </summary>
public static class ConfigExporter
{
    /// <summary>
    /// The current setup as an export. When <paramref name="includeSecrets"/> is true, the stream
    /// key and Twitch sign-in are read from the credential store and included; the caller must have
    /// warned the user first.
    /// </summary>
    public static async Task<AppSettings> CreateAsync(
        AppSettings settings,
        Keychain keychain,
        ITwitchSignInStore twitchStore,
        bool includeSecrets,
        CancellationToken ct = default)
    {
        if (!includeSecrets)
            return settings;

        var streamKey = settings.Destination is { } destination
            ? await keychain.GetAsync(destination, ct)
            : null;
        var twitchSignIn = await twitchStore.LoadAsync(ct);
        return settings with { Secrets = new ExportSecrets(streamKey, twitchSignIn) };
    }

    /// <summary>Writes a configuration to a file.</summary>
    public static void Write(AppSettings settings, string path)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        using var file = File.Create(path);
        JsonSerializer.Serialize(file, settings, AppSettingsJsonContext.Default.AppSettings);
    }

    /// <summary>Reads a configuration from a file. Throws when the file isn't valid.</summary>
    public static AppSettings Read(string path)
    {
        using var file = File.OpenRead(path);
        return JsonSerializer.Deserialize(file, AppSettingsJsonContext.Default.AppSettings)
            ?? throw new InvalidDataException("The file is not a valid configuration.");
    }

    /// <summary>
    /// Makes content paths relative to <paramref name="baseDir"/> when they are inside it, so an
    /// export moved to another machine keeps working as long as the folder layout travels with it.
    /// Paths outside <paramref name="baseDir"/> stay absolute — they are machine-specific anyway.
    /// The yt-dlp binary path is left alone: it is a program, not content.
    /// </summary>
    public static AppSettings RelativizePaths(AppSettings settings, string baseDir)
    {
        string? Rel(string? path) =>
            path is not null && Path.IsPathFullyQualified(path) && IsUnder(path, baseDir)
                ? Path.GetRelativePath(baseDir, path)
                : path;

        return settings with
        {
            Folder = Rel(settings.Folder),
            Sources = settings.Sources?.Select(s => s with
            {
                Folder = Rel(s.Folder),
                Excluded = s.Excluded.Select(e => Rel(e) ?? e).ToArray(),
            }).ToArray(),
            VideoOrder = settings.VideoOrder?.Select(v => Rel(v) ?? v).ToArray(),
            ProcessedFolder = Rel(settings.ProcessedFolder),
            TwitchVideoCategories = settings.TwitchVideoCategories?.ToDictionary(
                pair => Rel(pair.Key) ?? pair.Key,
                pair => pair.Value),
        };
    }

    /// <summary>
    /// Resolves relative content paths against <paramref name="baseDir"/>, the folder the
    /// configuration was read from. Absolute paths are left as they are.
    /// </summary>
    public static AppSettings ResolvePaths(AppSettings settings, string baseDir)
    {
        string? Abs(string? path) =>
            path is not null && !Path.IsPathFullyQualified(path)
                ? Path.GetFullPath(path, baseDir)
                : path;

        return settings with
        {
            Folder = Abs(settings.Folder),
            Sources = settings.Sources?.Select(s => s with
            {
                Folder = Abs(s.Folder),
                Excluded = s.Excluded.Select(e => Abs(e) ?? e).ToArray(),
            }).ToArray(),
            VideoOrder = settings.VideoOrder?.Select(v => Abs(v) ?? v).ToArray(),
            ProcessedFolder = Abs(settings.ProcessedFolder),
            TwitchVideoCategories = settings.TwitchVideoCategories?.ToDictionary(
                pair => Abs(pair.Key) ?? pair.Key,
                pair => pair.Value),
        };
    }

    private static bool IsUnder(string path, string dir)
    {
        var relative = Path.GetRelativePath(dir, path);
        return relative != ".."
            && !relative.StartsWith($"..{Path.DirectorySeparatorChar}")
            && !Path.IsPathFullyQualified(relative);
    }
}
