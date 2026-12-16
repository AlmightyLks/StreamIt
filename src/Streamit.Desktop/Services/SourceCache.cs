using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Streamit.Engine.YouTube;

namespace Streamit.Desktop.Services;

/// <summary>What a source held when it was last read: its videos, and for a YouTube one the listing with their titles.</summary>
public sealed record CachedSource(string[] Videos, YouTubeListing? Listing = null);

/// <summary>
/// What each source held when it was last read, kept between runs so the queue is there as soon as
/// the app opens. One file per source; losing one only means reading that source again.
/// </summary>
public static class SourceCache
{
    private static readonly string Folder = Path.Combine(DiskUsage.DataFolder, "sources");

    private static readonly Lock Saving = new();

    /// <summary>What a source held last; null when it hasn't been read before.</summary>
    public static CachedSource? Load(string key)
    {
        try
        {
            using var file = File.OpenRead(FileOf(key));
            return JsonSerializer.Deserialize(file, AppSettingsJsonContext.Default.CachedSource) is { Videos: not null } cached ? cached : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Saves what a source holds; a failure to save is quiet, it is read again next time.</summary>
    public static void Save(string key, CachedSource source)
    {
        lock (Saving)
            try
            {
                Directory.CreateDirectory(Folder);
                var temporary = FileOf(key) + ".tmp";
                using (var file = File.Create(temporary))
                    JsonSerializer.Serialize(file, source, AppSettingsJsonContext.Default.CachedSource);
                File.Move(temporary, FileOf(key), overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
    }

    /// <summary>Forgets a source that was removed.</summary>
    public static void Delete(string key)
    {
        lock (Saving)
            try
            {
                File.Delete(FileOf(key));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
    }

    private static string FileOf(string key) =>
        Path.Combine(Folder, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16] + ".json");
}
