using System.Text.Json;
using System.Text.Json.Serialization;

namespace StreamIt.Desktop.Services;

/// <summary>
/// The window's geometry between runs, kept apart from the configuration: it is about this
/// installation's screen, not about what is streamed, so it is not part of profiles or exports.
/// </summary>
public sealed record WindowGeometry
{
    public double? Width { get; init; }
    public double? Height { get; init; }
    public bool? Maximized { get; init; }

    private static readonly string Path = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "streamit", "window-state.json");

    /// <summary>The saved window geometry, or null when there is none yet.</summary>
    public static WindowGeometry? Load()
    {
        try
        {
            using var file = File.OpenRead(Path);
            return JsonSerializer.Deserialize(file, WindowGeometryJsonContext.Default.WindowGeometry);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Saves the window geometry; a failure is quiet.</summary>
    public void Save()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            using var file = File.Create(Path);
            JsonSerializer.Serialize(file, this, WindowGeometryJsonContext.Default.WindowGeometry);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
        }
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(WindowGeometry))]
internal sealed partial class WindowGeometryJsonContext : JsonSerializerContext;
