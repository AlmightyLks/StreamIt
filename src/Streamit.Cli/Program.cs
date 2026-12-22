using System.CommandLine;
using System.CommandLine.Parsing;
using System.Globalization;
using System.Net.Sockets;
using Serilog;
using Serilog.Events;
using Streamit.Engine;
using Streamit.Engine.Control;
using Streamit.Engine.Destinations;
using Streamit.Engine.Sources;
using Streamit.Engine.Twitch;
using Streamit.Engine.YouTube;

const string YouTubeKeyVariable = "STREAMIT_YOUTUBE_KEY";
const string TwitchKeyVariable = "STREAMIT_TWITCH_KEY";

// Says what's wrong in plain words; the ranges are checked together with the config file's values.
static Func<ArgumentResult, int?> WholeNumber(string option) => result =>
{
    if (int.TryParse(result.Tokens.Single().Value, out var number))
        return number;

    result.AddError($"{option} must be a whole number.");
    return null;
};

var folderArgument = new Argument<string[]>("folders")
{
    Description = "Folders of videos to stream, played one after another. New videos added to them are found while streaming. Can also come from the config file",
    Arity = ArgumentArity.ZeroOrMore,
};

var excludeOption = new Option<string[]>("--exclude")
{
    Description = "A video inside the folders to leave out of the stream. Give it once per video",
};

var youTubeOption = new Option<string[]>("--youtube")
{
    Description = "A YouTube channel, playlist or video link to stream, after the folders. Give it once per link. New videos on it are found while streaming. Needs yt-dlp",
};

var youTubeModeOption = new Option<YouTubeMode?>("--youtube-mode")
{
    Description = $"download: each YouTube video is downloaded once and played from disk (default). stream: videos play straight from YouTube and nothing is stored, which suits channels of more than {YouTubeListing.StreamAboveCount} videos or {YouTubeListing.StreamAboveLength.TotalHours:0} hours",
    CustomParser = result =>
    {
        if (Enum.TryParse<YouTubeMode>(result.Tokens.Single().Value, ignoreCase: true, out var mode))
            return mode;

        result.AddError("--youtube-mode must be download or stream.");
        return null;
    },
};

var ytDlpOption = new Option<string?>("--yt-dlp")
{
    Description = "The yt-dlp program to read YouTube with. Default: yt-dlp on the PATH",
};

var configOption = new Option<string?>("--config")
{
    Description = "JSON file with folder, folders, exclude, youTube, youTubeMode, ytDlp, destination, port, bitrate, resolution, fps, prepareFolder, logFolder and twitch. Also reads a desktop app export. Options given here win over it",
};

var portOption = new Option<int?>("--port")
{
    Description = "Local UDP port to stream to. Default: 1234",
    CustomParser = WholeNumber("--port"),
};

var youTubeKeyOption = new Option<string?>("--youtube-key")
{
    Description = $"Stream to YouTube with this stream key instead of to the local port. Can also come from {YouTubeKeyVariable}",
};

var twitchKeyOption = new Option<string?>("--twitch-key")
{
    Description = $"Stream to Twitch with this stream key instead of to the local port. Can also come from {TwitchKeyVariable}",
};

var bitrateOption = new Option<int?>("--bitrate")
{
    Description = "Video bitrate in kbit/s. Default: 6000",
    CustomParser = WholeNumber("--bitrate"),
};

var resolutionOption = new Option<VideoSize?>("--resolution")
{
    Description = "Output size, like 1920x1080. Videos are scaled to fit, with black bars if their shape differs. Default: 1920x1080",
    CustomParser = result =>
    {
        if (VideoSize.TryParse(result.Tokens.Single().Value, out var size))
            return size;

        result.AddError("--resolution must be WIDTHxHEIGHT with even numbers, like 1920x1080.");
        return null;
    },
};

var fpsOption = new Option<int?>("--fps")
{
    Description = "Output frames per second, like 30 or 60. Default: 30",
    CustomParser = WholeNumber("--fps"),
};

var prepareOption = new Option<string?>("--prepare")
{
    Description = "Folder to process every video into ahead of time, skipping ones already processed, and then stream instead of the originals. Without it, videos are processed just in time as they play",
};

var logFolderOption = new Option<string?>("--log-folder")
{
    Description = "Where to write log files, one per day; the newest 14 are kept",
};

var titleOption = new Option<string?>("--title")
{
    Description = "When streaming to Twitch, set the stream's title for each video from this, with {video} and {source} in it. Needs streamit twitch login",
};

var categoryOption = new Option<string?>("--category")
{
    Description = $"When streaming to Twitch, the category for videos the config file gives none. Default: {TwitchConfig.AlwaysOn}",
};

var nameOption = ControlCommands.NameOption("What to call this stream, to run several at once and pick one with status, skip and stop");

var runCommand = new Command("run", "Stream until stopped, with Ctrl+C or the stop command")
{
    folderArgument,
    excludeOption,
    youTubeOption,
    youTubeModeOption,
    ytDlpOption,
    configOption,
    portOption,
    youTubeKeyOption,
    twitchKeyOption,
    bitrateOption,
    resolutionOption,
    fpsOption,
    prepareOption,
    logFolderOption,
    titleOption,
    categoryOption,
    nameOption,
};

runCommand.SetAction(async (parseResult, interrupted) =>
{
    // Ended by Ctrl+C, the system asking it to, or the stop command.
    using var stopping = CancellationTokenSource.CreateLinkedTokenSource(interrupted);
    var cancellationToken = stopping.Token;

    var configPath = parseResult.GetValue(configOption);
    StreamConfig config;
    ConversionProfile profile;
    LivestreamDestination destination;
    YtDlp? ytDlp = null;
    try
    {
        var commandLine = new StreamConfig
        {
            Folders = parseResult.GetValue(folderArgument) is { Length: > 0 } folders ? [.. folders.Select(Path.GetFullPath)] : null,
            Exclude = parseResult.GetValue(excludeOption) is { Length: > 0 } excluded ? [.. excluded.Select(Path.GetFullPath)] : null,
            YouTube = parseResult.GetValue(youTubeOption) is { Length: > 0 } links ? links : null,
            YouTubeMode = parseResult.GetValue(youTubeModeOption),
            YtDlp = parseResult.GetValue(ytDlpOption) is { } given ? Path.GetFullPath(given) : null,
            Port = parseResult.GetValue(portOption),
            Bitrate = parseResult.GetValue(bitrateOption),
            Resolution = parseResult.GetValue(resolutionOption),
            Fps = parseResult.GetValue(fpsOption),
            PrepareFolder = parseResult.GetValue(prepareOption),
            LogFolder = parseResult.GetValue(logFolderOption),
            Twitch = new TwitchConfig { Title = parseResult.GetValue(titleOption), Category = parseResult.GetValue(categoryOption) } is { IsUsed: true } twitchOptions
                ? twitchOptions
                : null,
        };
        DesktopConfigImport.Result? imported = null;
        config = configPath is null ? commandLine : commandLine.Over((imported = DesktopConfigImport.LoadAuto(configPath)).Config);

        // The stream's format videos are converted into, with these values where the options and
        // config file left it out. Filled in before the check, so a size or frame rate alone is fine.
        config = config with
        {
            Bitrate = config.Bitrate ?? 6000,
            Resolution = config.Resolution ?? new VideoSize(1920, 1080),
            Fps = config.Fps ?? 30,
        };
        profile = new(config.Resolution!.Value, config.Fps!.Value, config.Bitrate!.Value);

        if (config.GetProblem() is { } problem)
            throw new InvalidDataException(problem);

        if (config.YouTube is { Length: > 0 })
            ytDlp = YtDlp.Find(config.YtDlp) ?? throw new InvalidDataException(config.YtDlp is null
                ? "YouTube links need yt-dlp: install it, or give its path with --yt-dlp."
                : $"yt-dlp is not at {config.YtDlp}.");

        // Keys given as options win over the environment, which wins over a desktop export's.
        // The variables are read here, not as default values, so --help never prints a key.
        var environmentKeys = new StreamKeys(
            Environment.GetEnvironmentVariable(YouTubeKeyVariable),
            Environment.GetEnvironmentVariable(TwitchKeyVariable));
        if (imported?.StreamKey is { } importedKey)
        {
            environmentKeys = config.Destination switch
            {
                StreamPlatform.YouTube => new(environmentKeys.YouTube ?? importedKey, environmentKeys.Twitch),
                StreamPlatform.Twitch => new(environmentKeys.YouTube, environmentKeys.Twitch ?? importedKey),
                _ => environmentKeys,
            };
        }
        destination = config.CreateDestination(
            new(parseResult.GetValue(youTubeKeyOption), parseResult.GetValue(twitchKeyOption)),
            environmentKeys);

        // A Twitch sign-in carried by a desktop export is kept for the channel updater.
        if (imported?.TwitchSignIn is { } signIn)
            await TwitchCommands.SignInFile.SaveAsync(signIn, cancellationToken);
    }
    catch (InvalidDataException e)
    {
        Console.Error.WriteLine(e.Message);
        return 1;
    }

    List<FolderSource> sources = [.. config.CreateSources()];
    var dataFolder = ControlCommands.DataFolder;
    var logFolder = Path.GetFullPath(config.LogFolder ?? Path.Combine(dataFolder, "logs"));
    using var log = new LoggerConfiguration()
        .WriteTo.Console(
            outputTemplate: "{Timestamp:HH:mm:ss} {Level:u3} {Message:lj}{NewLine}",
            formatProvider: CultureInfo.InvariantCulture)
        .WriteTo.File(
            Path.Combine(logFolder, "streamit-.log"),
            outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} {Level:u3} {Message:lj}{NewLine}",
            formatProvider: CultureInfo.InvariantCulture,
            rollingInterval: RollingInterval.Day,
            rollOnFileSizeLimit: true,
            fileSizeLimitBytes: 10 * 1024 * 1024,
            retainedFileCountLimit: 14)
        .CreateLogger();

    void WriteEntry(LogEntry entry) => log.Write(entry.Severity switch
    {
        LogSeverity.Error => LogEventLevel.Error,
        LogSeverity.Warning => LogEventLevel.Warning,
        _ => LogEventLevel.Information,
    }, entry.Template, entry.Values);

    List<YouTubeDownloader> downloaders = [];
    Dictionary<string, (string Link, YouTubeDownloader Downloader)> downloadFolders = [];
    List<YouTubeSource> youTubeSources = [];
    List<FolderSource> ownFolders = [.. sources]; // The folders given, before downloaded YouTube videos join them
    string[]? outputs = null;
    Livestream? livestream = null;
    TwitchFollower? twitch = null;
    using var youTubeGameHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    var youTubeGames = new YouTubeGames(youTubeGameHttp);
    DateTimeOffset? startedAt = null;
    var destinationName = destination switch
    {
        YouTubeDestination => "YouTube",
        TwitchDestination => "Twitch",
        LocalDestination local => $"local port {local.Port}",
        _ => destination.ToString(),
    };

    // Takes status, skip and stop from the first moment, also while videos are still being converted.
    var name = parseResult.GetValue(nameOption)!;
    ControlServer? control = null;
    try
    {
        control = await ControlServer.StartAsync(ControlSocket.PathFor(dataFolder, name),
            GetStatusAsync, () => livestream?.Skip() is true, stopping.Cancel, cancellationToken);
        if (control is null)
        {
            Console.Error.WriteLine($"A stream named {name} is already running. Stop it first, or give this one another name with --name.");
            return 1;
        }
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or SocketException or ArgumentException)
    {
        // Streaming matters more than being able to control it from outside.
        log.Warning("The status, skip and stop commands won't reach this stream: {Error}", e.Message);
    }

    await using var controlled = control; // Closed last, which tells the stop command that the stream has ended

    // Everything but the stream key, which the destination leaves out.
    if (configPath is not null)
        log.Information("Config file: {Config}", Path.GetFullPath(configPath));
    log.Information("Log files: {LogFolder}", logFolder);

    try
    {
        // The GPU's encoder when the machine has one; the CPU's x264 is always there as the fallback.
        var encoder = await VideoEncoder.DetectAsync(cancellationToken);
        log.Information("Encoding video with {Encoder}", encoder);

        profile = profile with { Encoder = encoder };
        foreach (var source in sources)
            log.Information("Folder: {Folder}, leaving out {Excluded} videos", source.Path, source.Excluded.Count);

        // YouTube links play after the folders: downloaded ones from a folder of their own, filled in
        // the background and played like any folder; streamed ones straight from YouTube.
        var firstDownload = new TaskCompletionSource();
        foreach (var link in config.YouTube ?? [])
        {
            if (config.YouTubeMode is YouTubeMode.Stream)
            {
                var streamedSource = new YouTubeSource(ytDlp!, link);
                var listing = await streamedSource.RefreshAsync(cancellationToken);
                log.Information("YouTube: {Title}, {Count} videos, streamed straight from YouTube", listing.Title, listing.Videos.Count);
                streamedSource.Changed += () => log.Information("{Title} changed; new videos join the stream", listing.Title);
                streamedSource.StartWatching();
                youTubeSources.Add(streamedSource);
                continue;
            }

            var folder = YouTubeDownloader.FolderFor(Path.Combine(dataFolder, "youtube"), link);
            Directory.CreateDirectory(folder);
            var downloader = new YouTubeDownloader(ytDlp!, link, folder);
            downloader.Listed += listing =>
            {
                log.Information("YouTube: {Title}, {Count} videos, {Missing} still to download into {Folder}",
                    listing.Title, listing.Videos.Count, downloader.Missing, folder);
                if (downloader.Missing > 0 && listing.StreamingAdvice(new DriveInfo(folder).AvailableFreeSpace) is { } advice)
                    log.Warning("{Advice} Consider --youtube-mode stream, which plays straight from YouTube and stores nothing.", advice);
            };
            downloader.Downloaded += file =>
            {
                log.Information("Downloaded {Video}", Path.GetFileName(file));
                firstDownload.TrySetResult();
            };
            downloader.Failed += reason => log.Warning("YouTube: {Reason}", reason);
            downloader.Start();
            downloaders.Add(downloader);
            downloadFolders[Path.GetFullPath(folder)] = (link, downloader);
            sources.Add(new FolderSource(folder));
        }

        // With nothing on disk yet, the stream would find no videos and stop; it waits for the first download instead.
        if (downloaders.Count > 0 && youTubeSources.Count is 0)
        {
            var any = false;
            foreach (var source in sources)
                any |= await source.GetVideosAsync(cancellationToken).AnyAsync(cancellationToken);
            if (!any)
            {
                log.Information("Waiting for the first YouTube video to download…");
                await firstDownload.Task.WaitAsync(cancellationToken);
            }
        }

        LivestreamSettings settings;
        List<LivestreamSource> streamed;
        if (config.PrepareFolder is not { } prepareFolder)
        {
            // Converted just in time: the sender re-encodes each video as it plays, which costs CPU or GPU while streaming.
            settings = config.ToSettings();
            settings.Encoder = encoder;
            streamed = [.. sources];
            foreach (var source in sources)
                Watch(source, null);
            log.Information("Video: processed just in time at {BitrateKbps} kbit/s, {Size}, {FrameRate}",
                profile.BitrateKbps, profile.Resolution.ToString(), $"{profile.FrameRate} fps");
        }
        else
        {
            // One folder converts straight into the prepare folder; several each get a folder of their own in it.
            var prepared = Path.GetFullPath(prepareFolder);
            outputs = sources.Count is 1 ? [prepared] : PreparedFolders(prepared, sources);
            var preparedSources = new List<FolderSource>();
            for (var i = 0; i < sources.Count; i++)
            {
                log.Information("Processing videos in {Folder} into {Prepared}", sources[i].Path, outputs[i]);
                var result = await VideoConvert.PrepareAsync(sources[i], outputs[i], profile, WriteEntry, cancellationToken);
                log.Information(result.Converted is 0 ? "Every video was processed already." : "Processed {Count} videos.", result.Converted);
                preparedSources.Add(result.Source);

                // New videos are converted once they land, and the converted copy joins the stream.
                result.Source.StartWatching();
                Watch(sources[i], outputs[i]);
            }

            settings = new LivestreamSettings(); // Converted videos are already in the stream's format, so they are sent unchanged
            streamed = [.. preparedSources];
        }

        streamed.AddRange(youTubeSources);

        log.Information("Streaming to {Destination}", destination.ToString());
        using var several = new MultiSource(streamed);
        livestream = new Livestream
        {
            Source = streamed.Count is 1 ? streamed[0] : several,
            Destination = destination,
            Settings = settings,
            Log = WriteEntry,
            YtDlp = ytDlp,
            // Twitch ends streams at 48 hours; restart on purpose an hour before, resuming where it left off.
            PlannedRestartAfter = destination is TwitchDestination ? TimeSpan.FromHours(47) : null,
        };

        // The Twitch channel's title and category follow each video, when asked for and streaming to Twitch.
        if (config.Twitch is { IsUsed: true } twitchConfig)
        {
            if (destination is TwitchDestination)
                twitch = TwitchFollower.Start(twitchConfig, DescribeAsync, WriteEntry);
            else
                log.Warning("The Twitch title and category are only set when streaming to Twitch.");
            if (twitch is not null)
                livestream.OnAirChanged += twitch.OnAir;
        }

        startedAt = DateTimeOffset.Now;
        try
        {
            await livestream.StartAsync(cancellationToken);
        }
        finally
        {
            foreach (var watched in sources)
                watched.Dispose();
        }

        // Says when a folder changed; with a prepare folder, converts what is new into it, one run at a time.
        void Watch(FolderSource watched, string? output)
        {
            var converting = new SemaphoreSlim(1);
            watched.Changed += async () =>
            {
                // Async void: every exception must be caught here or it crashes the process.
                try
                {
                    log.Information("{Folder} changed; new videos join the stream", watched.Path);
                    if (output is null)
                        return;

                    await converting.WaitAsync(cancellationToken);
                    try
                    {
                        await VideoConvert.PrepareAsync(watched, output, profile, WriteEntry, cancellationToken);
                    }
                    finally
                    {
                        converting.Release();
                    }
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception e)
                {
                    log.Error("Preparing {Folder} failed: {Error}", watched.Path, e.Message);
                }
            };
            watched.StartWatching();
        }
    }
    catch (OperationCanceledException)
    {
        log.Information("Stopped.");
    }
    catch (Exception e)
    {
        // Redacted as a whole: a failure to start ffmpeg can name its arguments, the stream key among them.
        log.Fatal("Streamit stopped unexpectedly: {Error}", destination.Redact(e.ToString()));
        return 1;
    }
    finally
    {
        if (twitch is not null)
            await twitch.DisposeAsync();
        foreach (var downloader in downloaders)
            downloader.Dispose();
        foreach (var youTubeSource in youTubeSources)
            youTubeSource.Dispose();
    }

    return 0;

    async Task<StreamStatus> GetStatusAsync(CancellationToken ct)
    {
        var channel = twitch?.Last;
        if (livestream is not { } stream)
            return new StreamStatus { Destination = destinationName, TwitchProblem = channel?.Problem };

        var (onAir, numbers) = (stream.NowPlaying, stream.GetStatistics());
        var next = onAir is { } playing
            ? await stream.Source.GetNextVideoAsync(playing.Video, ct) ?? await stream.Source.GetNextVideoAsync(null, ct)
            : null;

        return new StreamStatus
        {
            State = stream.State,
            Destination = destinationName,
            Uptime = DateTimeOffset.Now - startedAt,
            NowPlaying = onAir is { } now ? TitleOf(now.Video) : null,
            Position = onAir?.Position,
            Length = onAir is { } current ? Listed(current.Video) is { } listed ? listed.Duration : await Livestream.GetDurationAsync(current.Video, ct) : null,
            Next = next is null ? null : TitleOf(next),
            BitrateKbps = numbers.BitrateKbps,
            FrameRate = numbers.FrameRate,
            DroppedFrames = numbers.DroppedFrames,
            IsDownloadTooSlow = stream.IsDownloadTooSlow,
            TwitchTitle = channel?.Title,
            TwitchCategory = channel?.Category?.Name,
            TwitchProblem = channel?.Problem,
        };
    }

    // A video streamed from YouTube is known only by its link; its listing has its title and length.
    YouTubeVideo? Listed(string video) =>
        youTubeSources.SelectMany(source => source.Listing?.Videos ?? []).FirstOrDefault(listed => listed.Url == video);

    string TitleOf(string video) =>
        Listed(video)?.Title ?? (YtDlp.IsWebAddress(video) ? video : Path.GetFileNameWithoutExtension(video));


    // A video as the config names it: a converted copy stands for its original, a downloaded YouTube video for its link.
    async Task<VideoInfo> DescribeAsync(string video, bool withGame, CancellationToken ct)
    {
        foreach (var streamedSource in youTubeSources)
            if (streamedSource.Listing is { } listing && listing.Videos.FirstOrDefault(listed => listed.Url == video) is { } streamedVideo)
                return new VideoInfo(video, streamedVideo.Title, streamedSource.Url, listing.Title, withGame ? await GameOfAsync(streamedVideo, ct) : null, streamedVideo.Uploaded);

        var original = OriginalOf(video);
        if (Path.GetDirectoryName(original) is { } folder && downloadFolders.TryGetValue(folder, out var download)
            && YouTubeIdOf(original) is { } id && download.Downloader.Listing is { } downloaded
            && downloaded.Videos.FirstOrDefault(listed => listed.Id == id) is { } downloadedVideo)
            return new VideoInfo(downloadedVideo.Url, downloadedVideo.Title, download.Link, downloaded.Title, withGame ? await GameOfAsync(downloadedVideo, ct) : null, downloadedVideo.Uploaded);

        var source = ownFolders.FirstOrDefault(own => IsInside(own.Path, original));
        return new VideoInfo(original, Path.GetFileNameWithoutExtension(original), source?.Path, source is null ? null : Path.GetFileName(source.Path), CreationDate: File.GetCreationTimeUtc(original));
    }

    // The original of a converted copy, found by its place in the folder and its name without the extension; the video itself otherwise.
    string OriginalOf(string video)
    {
        for (var i = 0; outputs is not null && i < outputs.Length; i++)
        {
            if (!IsInside(outputs[i], video))
                continue;
            var relative = Path.GetRelativePath(outputs[i], video);
            var folder = Path.Combine(sources[i].Path, Path.GetDirectoryName(relative) ?? "");
            var stem = Path.GetFileNameWithoutExtension(relative);
            return Directory.Exists(folder)
                ? Directory.EnumerateFiles(folder).FirstOrDefault(file => Path.GetFileNameWithoutExtension(file) == stem) ?? video
                : video;
        }
        return video;
    }

    async Task<string?> GameOfAsync(YouTubeVideo video, CancellationToken ct) =>
        config.Twitch?.YouTubeGames is false ? null
        : video.Game ?? await youTubeGames.GetAsync(video.Id, ct);
});

var rootCommand = new RootCommand("Streams folders of videos, and YouTube channels and playlists, as one continuous livestream") { runCommand, TwitchCommands.Create() };
foreach (var command in ControlCommands.Create())
    rootCommand.Add(command);
foreach (var command in Milestone3Commands.Create())
    rootCommand.Add(command);

return await rootCommand.Parse(args).InvokeAsync();

// A folder per source inside the prepare folder, named after the source's folder, with a number
// added when two share a name.
static string[] PreparedFolders(string prepared, IReadOnlyList<FolderSource> sources)
{
    var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    return [.. sources.Select(source =>
    {
        var name = Path.GetFileName(source.Path) is { Length: > 0 } own ? own : "videos";
        var unique = name;
        for (var n = 2; !used.Add(unique); n++)
            unique = $"{name}-{n}";
        return Path.Combine(prepared, unique);
    })];
}

static bool IsInside(string folder, string path) =>
    Path.GetRelativePath(folder, path) is var relative && relative is not ("." or "..") && !relative.StartsWith($"..{Path.DirectorySeparatorChar}") && !Path.IsPathRooted(relative);

// The id downloaded videos carry at the end of their names, like "2026-01-02 Title [dQw4w9WgXcQ]".
static string? YouTubeIdOf(string file) =>
    Path.GetFileNameWithoutExtension(file) is [.., '[', _, _, _, _, _, _, _, _, _, _, _, ']'] name ? name[^12..^1] : null;
