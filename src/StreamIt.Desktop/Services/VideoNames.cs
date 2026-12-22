using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using StreamIt.Engine.YouTube;

namespace StreamIt.Desktop.Services;

/// <summary>
/// The names videos are shown by. A file is shown by its name; a video streamed from YouTube, which
/// the stream knows only by its link, by its title; a downloaded one without its date and id.
/// </summary>
public static partial class VideoNames
{
    private static readonly ConcurrentDictionary<string, YouTubeVideo> Streamed = new(StringComparer.Ordinal);

    /// <summary>Remembers the titles and lengths of a YouTube source's videos, by their links.</summary>
    public static void Remember(YouTubeListing listing)
    {
        foreach (var video in listing.Videos)
            Streamed[video.Url] = video;
    }

    /// <summary>The YouTube video a link plays, when it is one a source listed.</summary>
    public static YouTubeVideo? YouTubeVideoOf(string video) => Streamed.GetValueOrDefault(video);

    /// <summary>What to call a video in the lists.</summary>
    public static string Of(string video)
    {
        if (Streamed.TryGetValue(video, out var streamed))
            return streamed.Title;
        if (YtDlp.IsWebAddress(video))
            return video;

        var name = Path.GetFileName(video);
        return Downloaded().Match(name) is { Success: true } match ? match.Groups["title"].Value : name;
    }

    /// <summary>The YouTube id of a downloaded video, from its file name; null for any other file.</summary>
    public static string? YouTubeIdOf(string file) =>
        Downloaded().Match(Path.GetFileName(file)) is { Success: true } match ? match.Groups["id"].Value : null;

    /// <summary>The YouTube video with this id, when a source listed it; null otherwise.</summary>
    public static YouTubeVideo? YouTubeVideoById(string id) =>
        Streamed.Values.FirstOrDefault(video => video.Id == id);

    /// <summary>
    /// The upload date of a downloaded YouTube video, parsed from its file name's prefix.
    /// Channel downloads are prefixed with the upload date (yyyy-MM-dd); playlist downloads
    /// with a sequence number, which is not a date and yields null.
    /// </summary>
    public static DateTimeOffset? UploadedOf(string file)
    {
        var match = Downloaded().Match(Path.GetFileName(file));
        if (!match.Success)
            return null;

        return DateTimeOffset.TryParseExact(match.Groups[1].Value, "yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var date)
            ? date
            : null;
    }

    /// <summary>How long a video streamed from YouTube is, as its source listed it.</summary>
    public static TimeSpan? DurationOf(string video) => Streamed.GetValueOrDefault(video)?.Duration;

    // "2024-05-01 Title [dQw4w9WgXcQ].mp4" or "0012 Title [dQw4w9WgXcQ].mp4", as the downloader names them.
    [GeneratedRegex(@"^(\d{4}-\d{2}-\d{2}|\d{4}) (?<title>.+) \[(?<id>[\w-]{11})\]\.mp4$")]
    private static partial Regex Downloaded();
}
