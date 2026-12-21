using System.Globalization;
using System.Text.RegularExpressions;

namespace Streamit.Engine.Twitch;

/// <summary>
/// Fills in a title template, such as <c>{video} | 24/7 reruns</c>, for the video on air.
/// Variables: <c>{video}</c>, <c>{source}</c>, and <c>{creation_date}</c>, the last of which
/// accepts a format after a colon, such as <c>{creation_date:yyyy-MM-dd}</c>.
/// </summary>
public static partial class TwitchTitle
{
    /// <summary>The longest title Twitch takes.</summary>
    public const int MaxLength = 140;

    private const string Ellipsis = "…";

    /// <summary>
    /// The title for a video: <c>{video}</c>, <c>{source}</c> and <c>{creation_date}</c> filled in,
    /// spaces tidied, and shortened to <see cref="MaxLength"/>, the video's name first so the rest
    /// of the template still fits. Null when nothing is left, since Twitch takes no empty title.
    /// </summary>
    public static string? Render(string template, string video, string? source, DateTimeOffset? creationDate = null)
    {
        var title = Fill(template, video, source, creationDate);
        if (title.Length > MaxLength)
        {
            // Room the video's name has once the rest of the title is counted. A one-letter stand-in
            // keeps the spaces around it, which an empty name would tidy away.
            var room = MaxLength - (Fill(template, "x", source, creationDate).Length - 1) - Ellipsis.Length;
            if (room > 0)
                title = Fill(template, Cut(video, room) + Ellipsis, source, creationDate);
            if (title.Length > MaxLength)
                title = Cut(title, MaxLength - Ellipsis.Length) + Ellipsis;
        }

        return title.Length > 0 ? title : null;
    }

    private static string Fill(string template, string video, string? source, DateTimeOffset? creationDate)
    {
        var filled = template
            .Replace("{video}", video)
            .Replace("{source}", source ?? "");

        // {creation_date} or {creation_date:format}
        filled = CreationDate().Replace(filled, match =>
        {
            var format = match.Groups["format"].Value;
            if (creationDate is not { } date)
                return "";
            return format.Length == 0
                ? date.ToString(CultureInfo.InvariantCulture)
                : date.ToString(format, CultureInfo.InvariantCulture);
        });

        return Spaces().Replace(filled, " ").Trim();
    }

    // The longest start of the text, in whole characters as people see them, that fits in this many chars.
    private static string Cut(string text, int length)
    {
        // Where each character starts, and the end; the last of these within the length is where to cut.
        int[] bounds = [.. StringInfo.ParseCombiningCharacters(text), text.Length];
        return text[..bounds.Last(bound => bound <= length)].TrimEnd();
    }

    [GeneratedRegex(@"\{creation_date(?::(?<format>[^}]*))?\}")]
    private static partial Regex CreationDate();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
