using System.Diagnostics;
using System.Text.Json;

namespace Streamit.Desktop.Services;

/// <summary>A video that was on air, how far it got, and when.</summary>
public sealed record PlayedVideo(string Video, double PositionSeconds, DateTimeOffset At)
{
    public TimeSpan Position => TimeSpan.FromSeconds(PositionSeconds);
}

/// <summary>
/// The videos played most recently, newest first, kept between runs so the next stream can pick up
/// where the last one left off. Saved in its own file, now and again while live and when it stops.
/// </summary>
public static class PlayHistory
{
    /// <summary>How many videos are remembered.</summary>
    private const int Kept = 20;

    /// <summary>How often the position of the video on air is saved, so a crash loses little.</summary>
    private static readonly TimeSpan SaveEvery = TimeSpan.FromSeconds(10);

    private static readonly string FilePath = Path.Combine(DiskUsage.DataFolder, "history.json");

    private static List<PlayedVideo>? _played;
    private static long _savedAt;

    /// <summary>Raised when a video joins the history, or the one on top moves on.</summary>
    public static event Action? Changed;

    /// <summary>The videos played most recently, newest first.</summary>
    public static IReadOnlyList<PlayedVideo> Recent => _played ??= Load();

    /// <summary>The video that was on air last, or null when nothing has played yet.</summary>
    public static PlayedVideo? Last => Recent.FirstOrDefault();

    /// <summary>
    /// Notes the video on air and how far into it. A new video goes on top and is saved at once;
    /// the one on top is saved again every few seconds as it plays.
    /// </summary>
    public static void Record(string video, TimeSpan position)
    {
        var played = _played ??= Load();
        var isNew = played is not [var top, ..] || top.Video != video;
        if (isNew)
            played.RemoveAll(entry => entry.Video == video);
        else
            played.RemoveAt(0);

        played.Insert(0, new PlayedVideo(video, position.TotalSeconds, DateTimeOffset.Now));
        if (played.Count > Kept)
            played.RemoveRange(Kept, played.Count - Kept);

        if (isNew || Stopwatch.GetElapsedTime(_savedAt) >= SaveEvery)
            Save();
        if (isNew)
            Changed?.Invoke();
    }

    /// <summary>Saves the history; a failure to save is quiet, streaming works without it.</summary>
    public static void Save()
    {
        if (_played is null)
            return;

        _savedAt = Stopwatch.GetTimestamp();
        try
        {
            Directory.CreateDirectory(DiskUsage.DataFolder);
            var temporary = FilePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(_played.ToArray(), AppSettingsJsonContext.Default.PlayedVideoArray));
            File.Move(temporary, FilePath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static List<PlayedVideo> Load()
    {
        try
        {
            return [.. JsonSerializer.Deserialize(File.ReadAllText(FilePath), AppSettingsJsonContext.Default.PlayedVideoArray) ?? []];
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
