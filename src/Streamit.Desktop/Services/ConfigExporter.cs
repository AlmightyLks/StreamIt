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
}
