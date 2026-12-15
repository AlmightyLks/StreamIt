using System.Text.Json;
using System.Text.Json.Serialization;

namespace Streamit.Desktop.Services;

/// <summary>
/// The app's settings between runs: the window's size, and the last setup, so the app opens ready
/// to go live again. Stream keys are not here; they live in the system's credential store.
/// </summary>
public sealed record AppSettings
{
    public double? Width { get; init; }
    public double? Height { get; init; }
    public bool? Maximized { get; init; }
    public string? Destination { get; init; }
    public string? Folder { get; init; }
    public bool? SendUnchanged { get; init; }
    public string? Resolution { get; init; }
    public string? CustomResolution { get; init; }
    public int? FrameRate { get; init; }
    public int? BitrateKbps { get; init; }
    public bool? Shuffle { get; init; }
    public bool? ConvertAhead { get; init; }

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

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class AppSettingsJsonContext : JsonSerializerContext;
