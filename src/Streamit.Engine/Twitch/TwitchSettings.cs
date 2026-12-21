namespace Streamit.Engine.Twitch;

/// <summary>What to change on Twitch for each video.</summary>
/// <param name="TitleTemplate">The title template; null leaves the title as it is.</param>
/// <param name="Categories">Which category each video gets; null leaves the category as it is.</param>
/// <param name="UseYouTubeGames">Whether a YouTube video's game, when YouTube lists one, picks its category.</param>
public sealed record TwitchSettings(string? TitleTemplate, TwitchCategories? Categories, bool UseYouTubeGames = true);

/// <summary>What was last set on Twitch, and what went wrong since, if anything.</summary>
public sealed record TwitchUpdate(string? Title, TwitchCategory? Category, string? Problem);
