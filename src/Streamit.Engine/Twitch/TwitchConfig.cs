namespace Streamit.Engine.Twitch;

/// <summary>The "twitch" section of a config file: what to set on the channel for each video.</summary>
public sealed record TwitchConfig
{
    /// <summary>The name Twitch's own category for streams that are always on goes by.</summary>
    public const string AlwaysOn = "Always On";

    /// <summary>The value that gives a video the fallback category even when its source has another.</summary>
    public const string Fallback = "fallback";

    /// <summary>The title template, with {video} and {source} in it.</summary>
    public string? Title { get; init; }

    /// <summary>The category for videos nothing else gives one; Always On when not given.</summary>
    public string? Category { get; init; }

    /// <summary>Categories by folder, YouTube link or single video.</summary>
    public Dictionary<string, string>? Categories { get; init; }

    /// <summary>Whether a YouTube video's game picks its category. Default: yes.</summary>
    public bool? YouTubeGames { get; init; }

    /// <summary>Whether anything here asks to change the channel.</summary>
    public bool IsUsed => Title is not null || Category is not null || Categories is { Count: > 0 };

    /// <summary>These values, with <paramref name="fallback"/>'s wherever one is missing.</summary>
    public TwitchConfig Over(TwitchConfig? fallback) => fallback is null ? this : new()
    {
        Title = Title ?? fallback.Title,
        Category = Category ?? fallback.Category,
        Categories = Categories ?? fallback.Categories,
        YouTubeGames = YouTubeGames ?? fallback.YouTubeGames,
    };

    /// <summary>
    /// Looks every category up on Twitch. A name Twitch doesn't know is left out and said in the problems.
    /// Throws <see cref="TwitchException"/> when Twitch can't be reached or the sign-in is refused, so the caller can try again later.
    /// </summary>
    /// <param name="sources">The folders and YouTube links the stream plays; any other key is a single video.</param>
    public async Task<(TwitchCategories Categories, IReadOnlyList<string> Problems)> ResolveAsync(
        TwitchAuth auth, TwitchClient client, IReadOnlyCollection<string> sources, CancellationToken ct)
    {
        List<string> problems = [];

        var fallback = await FindAsync(Category ?? AlwaysOn);
        if (fallback is null && Category is not null)
            fallback = await FindAsync(AlwaysOn);
        fallback ??= new TwitchCategory("", AlwaysOn); // Twitch always has Always On; an empty ID leaves the category as it is

        Dictionary<string, TwitchCategory> bySource = [];
        Dictionary<string, TwitchCategory?> byVideo = [];
        foreach (var (key, name) in Categories ?? [])
        {
            if (string.Equals(name, Fallback, StringComparison.OrdinalIgnoreCase))
                byVideo[key] = null;
            else if (await FindAsync(name) is { } category)
            {
                if (sources.FirstOrDefault(source => SameSource(source, key)) is { } source)
                    bySource[source] = category; // Under the source's own spelling, which is what videos name
                else
                    byVideo[key] = category;
            }
        }

        return (new TwitchCategories(fallback, bySource, byVideo), problems);

        async Task<TwitchCategory?> FindAsync(string name)
        {
            if (await auth.CallAsync(signIn => client.FindCategoryAsync(signIn.AccessToken, name, ct), ct) is { } found)
                return found;

            var closest = await auth.CallAsync(signIn => client.SearchCategoriesAsync(signIn.AccessToken, name, 3, ct), ct);
            problems.Add(closest is []
                ? $"Twitch has no category named \"{name}\"."
                : $"Twitch has no category named \"{name}\"; closest: {string.Join(", ", closest.Take(3).Select(category => category.Name))}");
            return null;
        }
    }

    // A folder may be written with a trailing slash, and on Windows in any case.
    private static bool SameSource(string source, string key) =>
        string.Equals(Path.TrimEndingDirectorySeparator(source), Path.TrimEndingDirectorySeparator(key),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>The settings the channel updater works from, with the categories <see cref="ResolveAsync"/> found.</summary>
    public TwitchSettings ToSettings(TwitchCategories categories) => new(Title, categories, YouTubeGames ?? true);
}
