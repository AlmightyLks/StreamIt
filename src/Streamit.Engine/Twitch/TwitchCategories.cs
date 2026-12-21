namespace Streamit.Engine.Twitch;

/// <summary>A Twitch category (a game, or one such as Always On): its id, which is what's sent, and its name.</summary>
public sealed record TwitchCategory(string Id, string Name);

/// <summary>
/// What the Twitch updater needs to know about a video.
/// </summary>
/// <param name="Key">A folder video's full path, or a YouTube video's watch link.</param>
/// <param name="Name">What the video is shown by: a file's name without extension, or a YouTube video's title.</param>
/// <param name="SourceKey">The folder's full path, or the YouTube source's link; null for a video on its own.</param>
/// <param name="SourceName">The folder's name, or the YouTube source's title.</param>
/// <param name="YouTubeGame">The game YouTube lists for the video, when it is a YouTube video with one.</param>
/// <param name="CreationDate">The video's creation or upload date, when known.</param>
public sealed record VideoInfo(string Key, string Name, string? SourceKey, string? SourceName, string? YouTubeGame = null, DateTimeOffset? CreationDate = null);

/// <summary>
/// Which category each video streams under: its own, else the game YouTube lists for it, else its
/// source's, else the fallback. A video can be set to the fallback on purpose: a null in
/// <paramref name="ByVideo"/>.
/// </summary>
public sealed record TwitchCategories(
    TwitchCategory Fallback,
    IReadOnlyDictionary<string, TwitchCategory> BySource,
    IReadOnlyDictionary<string, TwitchCategory?> ByVideo)
{
    /// <param name="youTubeGame">The Twitch category already found for the video's YouTube game, or null.</param>
    public TwitchCategory For(VideoInfo video, TwitchCategory? youTubeGame)
    {
        if (ByVideo.TryGetValue(video.Key, out var own))
            return own ?? Fallback;

        return youTubeGame
            ?? (video.SourceKey is { } source ? BySource.GetValueOrDefault(source) : null)
            ?? Fallback;
    }
}
