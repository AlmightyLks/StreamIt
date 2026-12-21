using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CliWrap;
using CliWrap.Buffered;

namespace Streamit.Engine.YouTube;

/// <summary>
/// Runs yt-dlp, which reads YouTube: what a channel or playlist holds, a video's download, and the
/// links its picture and sound play from.
/// </summary>
/// <param name="executable">The yt-dlp program: a path, or a name found on the PATH.</param>
public sealed class YtDlp(string executable = "yt-dlp")
{
    /// <summary>
    /// Which version of a video to take: H.264 picture up to 1080p with AAC sound, which streams
    /// unchanged, else the best single file.
    /// </summary>
    internal const string Format = "bv*[vcodec^=avc1][height<=1080]+ba[acodec^=mp4a]/b[vcodec^=avc1][acodec^=mp4a]/b";

    public string Executable { get; } = executable;

    /// <summary>
    /// The yt-dlp to use: <paramref name="preferred"/> when it is given and there, else one on the PATH;
    /// null when there is none.
    /// </summary>
    public static YtDlp? Find(string? preferred = null)
    {
        if (!string.IsNullOrWhiteSpace(preferred))
            return File.Exists(preferred) ? new YtDlp(Path.GetFullPath(preferred)) : null;

        var names = OperatingSystem.IsWindows() ? ["yt-dlp.exe"] : new[] { "yt-dlp", "yt-dlp_linux", "yt-dlp_macos" };
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        return folders.SelectMany(folder => names.Select(name => Path.Combine(folder, name))).FirstOrDefault(File.Exists) is { } found
            ? new YtDlp(found)
            : null;
    }

    /// <summary>
    /// Every video a channel, playlist or single video link holds, in play order. A channel plays the
    /// chosen <paramref name="tabs"/> one after another, each oldest first, since its listing gives no
    /// dates to mix them by; a playlist plays as it is. Live and upcoming streams are left out.
    /// </summary>
    /// <exception cref="InvalidOperationException">yt-dlp could not read the link.</exception>
    public async Task<YouTubeListing> ListAsync(string url, YouTubeTabs tabs = YouTubeTabs.Videos, CancellationToken cancellationToken = default)
    {
        url = url.Trim();
        if (!IsChannelHome(url))
        {
            var (title, videos) = await ListOneAsync(url, YouTubeTabs.Videos, IsChannel(url), cancellationToken);
            return new YouTubeListing(url, title, IsChannel(url), videos);
        }

        // A channel without a tab (no shorts, say) says so as an error; only all of them failing is one.
        var chosen = Enum.GetValues<YouTubeTabs>().Where(tab => tab is not YouTubeTabs.All && tabs.HasFlag(tab)).ToList();
        var listed = await Task.WhenAll(chosen.Select(async tab =>
        {
            try
            {
                return (Listing: await ListOneAsync(ChannelTab(url, tab), tab, channel: true, cancellationToken), Error: (string?)null);
            }
            catch (InvalidOperationException e)
            {
                return (Listing: (Title: "", Videos: (List<YouTubeVideo>)[]), Error: e.Message);
            }
        }));

        if (listed.All(tab => tab.Error is not null) && listed.FirstOrDefault().Error is { } error)
            throw new InvalidOperationException(error);

        var channelTitle = listed.Select(tab => tab.Listing.Title).FirstOrDefault(title => title.Length > 0) ?? url;
        return new YouTubeListing(url, channelTitle, IsChannel: true,
            [.. listed.SelectMany(tab => tab.Listing.Videos).DistinctBy(video => video.Id)]);
    }

    /// <summary>One listing: its title, and its videos with a channel's oldest first.</summary>
    private async Task<(string Title, List<YouTubeVideo> Videos)> ListOneAsync(string url, YouTubeTabs tab, bool channel, CancellationToken cancellationToken)
    {
        var result = await RunAsync(["--flat-playlist", "--dump-single-json", url], cancellationToken);

        using var json = JsonDocument.Parse(result);
        var root = json.RootElement;
        var entries = root.TryGetProperty("entries", out var list) ? list.EnumerateArray().ToList() : [root];

        var videos = entries
            .Where(entry => Text(entry, "live_status") is not ("is_live" or "is_upcoming" or "post_live"))
            .Select(entry => new YouTubeVideo(
                Text(entry, "id") ?? "",
                Text(entry, "title") ?? Text(entry, "id") ?? "",
                Number(entry, "duration") is { } seconds ? TimeSpan.FromSeconds(seconds) : null,
                Number(entry, "timestamp") is { } stamp ? DateTimeOffset.FromUnixTimeSeconds((long)stamp) : null,
                tab))
            .Where(video => video.Id.Length > 0)
            .DistinctBy(video => video.Id)
            .ToList();

        // A channel lists its newest first; a 24/7 loop tells its story from the start.
        if (channel)
            videos.Reverse();

        var title = Text(root, "channel") ?? Text(root, "title") ?? url;
        return (channel ? title : Text(root, "title") ?? title, videos);
    }

    /// <summary>Downloads a video as one MP4 file at <paramref name="file"/>.</summary>
    /// <exception cref="InvalidOperationException">yt-dlp could not download it.</exception>
    public async Task DownloadAsync(YouTubeVideo video, string file, CancellationToken cancellationToken = default)
    {
        // Downloaded next to the target under another name and moved in once whole, so a folder
        // being watched never sees half a video.
        var partial = file + ".download";
        await RunAsync(
        [
            "--format", Format,
            "--merge-output-format", "mp4",     // Picture and sound in one MP4
            "--no-playlist",                    // Just this video
            "--no-part",                        // Written straight to the partial name
            "--output", partial + ".%(ext)s",
            video.Url,
        ], cancellationToken);

        var written = Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(file))!, Path.GetFileName(partial) + ".*")
            .FirstOrDefault(path => path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"yt-dlp left no video for {video.Url}.");
        File.Move(written, file, overwrite: true);
    }

    /// <summary>
    /// The links a video's picture and sound play from right now: one, or one each. They stop working
    /// after a few hours, so they are asked for just before playing. YouTube refuses some links for
    /// their first few seconds, so they are handed out once they answer.
    /// </summary>
    /// <exception cref="InvalidOperationException">yt-dlp could not read the video.</exception>
    public async Task<IReadOnlyList<string>> GetStreamUrlsAsync(string url, CancellationToken cancellationToken = default)
    {
        var output = await RunAsync(["--format", Format, "--get-url", "--no-playlist", url], cancellationToken);
        var urls = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (urls.Length is 0)
            throw new InvalidOperationException($"yt-dlp gave no link for {url}.");

        await Task.WhenAll(urls.Where(IsWebAddress).Select(link => WaitUntilReadableAsync(link, cancellationToken)));
        return urls;
    }

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>How long a new link may be refused before it is handed out as it is.</summary>
    private static readonly TimeSpan LinkWait = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Waits while a link is refused as forbidden, asking for its first bytes now and again. Any other
    /// answer, or none, is left for the reader to deal with.
    /// </summary>
    private static async Task WaitUntilReadableAsync(string link, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(started) < LinkWait)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, link);
                request.Headers.Range = new RangeHeaderValue(0, 1);
                using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if (response.StatusCode is not HttpStatusCode.Forbidden)
                    return;
            }
            catch (Exception e) when (e is HttpRequestException || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(0.5), cancellationToken);
        }
    }

    /// <summary>Whether a web address is one yt-dlp plays from, rather than a file.</summary>
    public static bool IsWebAddress(string video) =>
        video.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || video.StartsWith("http://", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a link is a whole channel rather than a playlist or a video.</summary>
    internal static bool IsChannel(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && !uri.Query.Contains("list=", StringComparison.Ordinal)
        && uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries) is [var first, ..]
        && (first.StartsWith('@') || first is "channel" or "c" or "user");

    /// <summary>
    /// Whether a link is to a channel itself, not one of its tabs: listed as is, it would give its tabs
    /// (videos, shorts, live) as playlists of their own, so each chosen tab is listed instead.
    /// </summary>
    internal static bool IsChannelHome(string url) =>
        IsChannel(url) && Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries) is [var first, ..] parts
        && parts.Length == (first.StartsWith('@') ? 1 : 2);

    /// <summary>The link to one tab of a channel, like https://www.youtube.com/@name/shorts.</summary>
    internal static string ChannelTab(string url, YouTubeTabs tab) =>
        !IsChannelHome(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) ? url
            : $"{uri.GetLeftPart(UriPartial.Path).TrimEnd('/')}/{tab switch
            {
                YouTubeTabs.Shorts => "shorts",
                YouTubeTabs.Streams => "streams",
                _ => "videos",
            }}";

    private async Task<string> RunAsync(IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        BufferedCommandResult result;
        try
        {
            result = await Cli.Wrap(Executable)
                .WithArguments(["--ignore-config", "--no-progress", "--no-warnings", .. JsRuntimes(), .. arguments])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(Encoding.UTF8, cancellationToken);
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new InvalidOperationException($"yt-dlp could not be started from {Executable}: {e.Message}", e);
        }

        if (result.ExitCode == 0)
            return result.StandardOutput;

        var error = result.StandardError.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault(line => line.StartsWith("ERROR", StringComparison.Ordinal)) ?? result.StandardError.Trim();
        throw new InvalidOperationException(error.Length > 0 ? error : $"yt-dlp exited with code {result.ExitCode}.");
    }

    /// <summary>
    /// The JavaScript runtimes on the PATH, which yt-dlp uses to read YouTube fully. yt-dlp only
    /// looks for Deno by itself; Node and Bun are just as good.
    /// </summary>
    private static IEnumerable<string> JsRuntimes()
    {
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (var runtime in new[] { "deno", "node", "bun" })
            if (folders.Any(folder => File.Exists(Path.Combine(folder, OperatingSystem.IsWindows() ? runtime + ".exe" : runtime))))
                yield return $"--js-runtimes={runtime}";
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String ? value.GetString() : null;

    private static double? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.Number ? value.GetDouble() : null;
}

/// <summary>Which of a channel's tabs a source plays from.</summary>
[Flags]
public enum YouTubeTabs
{
    Videos = 1,
    Shorts = 2,
    /// <summary>Past livestreams.</summary>
    Streams = 4,
    All = Videos | Shorts | Streams,
}

/// <summary>One YouTube video, as a channel or playlist lists it, with the channel tab it is on.</summary>
/// <param name="Game">The game YouTube lists for the video, once looked up with <see cref="YouTubeGame"/>; null until then or when it lists none.</param>
public sealed record YouTubeVideo(string Id, string Title, TimeSpan? Duration, DateTimeOffset? Uploaded, YouTubeTabs Tab = YouTubeTabs.Videos, string? Game = null)
{
    /// <summary>The video's own page, which is also what a streamed source plays.</summary>
    public string Url => $"https://www.youtube.com/watch?v={Id}";

    /// <summary>A small picture of the video, as YouTube shows it.</summary>
    public string ThumbnailUrl => $"https://i.ytimg.com/vi/{Id}/mqdefault.jpg";
}

/// <summary>What a channel or playlist holds.</summary>
public sealed record YouTubeListing(string Url, string Title, bool IsChannel, IReadOnlyList<YouTubeVideo> Videos)
{
    /// <summary>About how much 1080p video takes on disk per hour.</summary>
    internal const long BytesPerHour = 1_500_000_000;

    /// <summary>How many of its videos are on a channel's tab.</summary>
    public int Count(YouTubeTabs tab) => Videos.Count(video => video.Tab == tab);

    /// <summary>The same listing with only the videos on the given tabs.</summary>
    public YouTubeListing Only(YouTubeTabs tabs) => this with { Videos = [.. Videos.Where(video => tabs.HasFlag(video.Tab))] };

    /// <summary>Past this many videos, streaming is suggested over downloading.</summary>
    public const int StreamAboveCount = 50;

    /// <summary>Past this much video, streaming is suggested over downloading.</summary>
    public static readonly TimeSpan StreamAboveLength = TimeSpan.FromHours(10);

    /// <summary>How long every video together plays; videos without a known length count as the average.</summary>
    public TimeSpan TotalLength
    {
        get
        {
            var known = Videos.Where(video => video.Duration is not null).Select(video => video.Duration!.Value).ToList();
            if (known.Count is 0)
                return TimeSpan.Zero;

            var average = known.Average(length => length.TotalSeconds);
            return known.Aggregate(TimeSpan.Zero, (sum, length) => sum + length) + TimeSpan.FromSeconds(average * (Videos.Count - known.Count));
        }
    }

    /// <summary>About how many bytes downloading every video takes.</summary>
    public long EstimatedDownloadBytes => (long)(TotalLength.TotalHours * BytesPerHour);

    /// <summary>
    /// Why streaming is the better choice for this source, or null when downloading is fine: too many
    /// videos, too long, or more than <paramref name="freeBytes"/> of room on disk.
    /// </summary>
    public string? StreamingAdvice(long? freeBytes = null) => this switch
    {
        _ when freeBytes is { } free && EstimatedDownloadBytes > free * 0.8 =>
            $"Downloading takes about {Gigabytes(EstimatedDownloadBytes)}, more than the disk has room for.",
        { Videos.Count: > StreamAboveCount } =>
            $"{Videos.Count} videos is a lot to download (about {Gigabytes(EstimatedDownloadBytes)}).",
        _ when TotalLength > StreamAboveLength =>
            $"{TotalLength.TotalHours:0} hours of video is a lot to download (about {Gigabytes(EstimatedDownloadBytes)}).",
        _ => null,
    };

    private static string Gigabytes(long bytes) => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1_000_000_000.0:0.#} GB");
}

/// <summary>How a YouTube source gets its videos to the stream.</summary>
public enum YouTubeMode
{
    /// <summary>Each video is downloaded once and played from disk.</summary>
    Download,

    /// <summary>Each video plays straight from YouTube; nothing is stored.</summary>
    Stream,
}
