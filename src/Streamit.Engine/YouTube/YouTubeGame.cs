using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Streamit.Engine.YouTube;

/// <summary>
/// The game YouTube lists for a video, in the "Game" card under its description. yt-dlp doesn't read it,
/// so it comes from the watch page itself.
/// </summary>
public static partial class YouTubeGame
{
    private const string BrowserAgent = "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0 Safari/537.36";

    /// <summary>
    /// The game YouTube lists for the video, or null when it lists none or the page can't be read.
    /// Throws only when cancelled.
    /// </summary>
    public static async Task<string?> GetAsync(HttpClient http, string videoId, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://www.youtube.com/watch?v={Uri.EscapeDataString(videoId)}&hl=en");
            request.Headers.UserAgent.ParseAdd(BrowserAgent);
            request.Headers.AcceptLanguage.ParseAdd("en");
            using var response = await http.SendAsync(request, ct);
            return response.IsSuccessStatusCode ? Find(await response.Content.ReadAsStringAsync(ct)) : null;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>The game in a watch page's ytInitialData, or null when there is none or the page isn't as expected.</summary>
    internal static string? Find(string watchPage)
    {
        if (InitialData().Match(watchPage) is not { Success: true } match)
            return null;

        try
        {
            var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(watchPage[(match.Index + match.Length)..]));
            using var data = JsonDocument.ParseValue(ref reader);
            return Walk(data.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Walk(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                if (Content(element, "title") == "Game")
                    return Content(element, "trailingLabel");
                foreach (var property in element.EnumerateObject())
                    if (Walk(property.Value) is { } found)
                        return found;
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                    if (Walk(item) is { } found)
                        return found;
                break;
        }
        return null;
    }

    private static string? Content(JsonElement element, string name) =>
        element.TryGetProperty(name, out var label) && label.ValueKind is JsonValueKind.Object
            && label.TryGetProperty("content", out var content) && content.ValueKind is JsonValueKind.String
            ? content.GetString()
            : null;

    [GeneratedRegex(@"ytInitialData\s*=\s*")]
    private static partial Regex InitialData();
}

/// <summary>Each video's game, asked YouTube once per video.</summary>
public sealed class YouTubeGames(HttpClient http)
{
    private readonly ConcurrentDictionary<string, Task<string?>> _games = new(StringComparer.Ordinal);

    /// <summary>The game YouTube lists for the video, or null. Throws only when cancelled.</summary>
    public Task<string?> GetAsync(string videoId, CancellationToken ct) =>
        _games.GetOrAdd(videoId, id => YouTubeGame.GetAsync(http, id, CancellationToken.None)).WaitAsync(ct);
}
