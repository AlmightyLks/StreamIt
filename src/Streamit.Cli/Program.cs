using System.CommandLine;
using System.Globalization;
using Serilog;
using Serilog.Events;
using Streamit.Engine;
using Streamit.Engine.Destinations;
using Streamit.Engine.Sources;

const string YouTubeKeyVariable = "STREAMIT_YOUTUBE_KEY";
const string TwitchKeyVariable = "STREAMIT_TWITCH_KEY";

var folderArgument = new Argument<string>("folder")
{
    Description = "Folder of videos to stream",
};

var portOption = new Option<int>("--port")
{
    Description = "Local UDP port to stream to",
    DefaultValueFactory = _ => 1234,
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
    Description = "Video bitrate in kbit/s. Re-encodes the video live; leave out to copy the files unchanged",
    CustomParser = result =>
    {
        if (int.TryParse(result.Tokens.Single().Value, out var kbps) && kbps > 0)
            return kbps;

        result.AddError("--bitrate must be a whole number greater than 0.");
        return null;
    },
};

var resolutionOption = new Option<VideoSize?>("--resolution")
{
    Description = "Output size when re-encoding, like 1920x1080. Videos are scaled to fit, with black bars if their shape differs. Needs --bitrate",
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
    Description = "Output frames per second when re-encoding, like 30 or 60. Needs --bitrate",
    CustomParser = result =>
    {
        if (int.TryParse(result.Tokens.Single().Value, out var fps) && fps is > 0 and <= 240)
            return fps;

        result.AddError("--fps must be a whole number from 1 to 240.");
        return null;
    },
};

var logFolderOption = new Option<string>("--log-folder")
{
    Description = "Where to write log files, one per day; the newest 14 are kept",
    DefaultValueFactory = _ => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "streamit", "logs"),
};

var rootCommand = new RootCommand("Streams a folder of videos as one continuous livestream")
{
    folderArgument,
    portOption,
    youTubeKeyOption,
    twitchKeyOption,
    bitrateOption,
    resolutionOption,
    fpsOption,
    logFolderOption,
};

// Size and frame rate can only change when the video is re-encoded.
rootCommand.Validators.Add(result =>
{
    if (result.GetValue(bitrateOption) is null && (result.GetValue(resolutionOption) is not null || result.GetValue(fpsOption) is not null))
        result.AddError("--resolution and --fps need --bitrate, because they re-encode the video.");
});

rootCommand.SetAction(async (parseResult, cancellationToken) =>
{
    // Keys given as options win over the environment. The variables are read here, not as
    // default values, so --help never prints a key.
    var keys = (YouTube: Clean(parseResult.GetValue(youTubeKeyOption)), Twitch: Clean(parseResult.GetValue(twitchKeyOption)));
    if (keys is (null, null))
        keys = (Clean(Environment.GetEnvironmentVariable(YouTubeKeyVariable)), Clean(Environment.GetEnvironmentVariable(TwitchKeyVariable)));

    LivestreamDestination? destination = keys switch
    {
        (not null, not null) => null,
        ({ } youTubeKey, null) => new YouTubeDestination(youTubeKey),
        (null, { } twitchKey) => new TwitchDestination(twitchKey),
        _ => new LocalDestination(parseResult.GetValue(portOption)),
    };

    if (destination is null)
    {
        Console.Error.WriteLine("Give a stream key for YouTube or for Twitch, not both.");
        return 1;
    }

    var folder = Path.GetFullPath(parseResult.GetValue(folderArgument)!);
    var settings = new LivestreamSettings
    {
        VideoBitrateKbps = parseResult.GetValue(bitrateOption),
        Resolution = parseResult.GetValue(resolutionOption),
        FrameRate = parseResult.GetValue(fpsOption),
    };

    var logFolder = Path.GetFullPath(parseResult.GetValue(logFolderOption)!);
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

    // Everything but the stream key, which the destination leaves out.
    log.Information("Streaming {Folder} to {Destination}", folder, destination.ToString());
    if (settings.VideoBitrateKbps is { } kbps)
        log.Information("Video: re-encoded at {BitrateKbps} kbit/s, {Size}, {FrameRate}", kbps,
            settings.Resolution?.ToString() ?? "first video's size",
            settings.FrameRate is { } fps ? $"{fps} fps" : "first video's frame rate");
    else
        log.Information("Video: copied unchanged");
    log.Information("Log files: {LogFolder}", logFolder);

    var livestream = new Livestream
    {
        Source = new FolderSource(folder),
        Destination = destination,
        Settings = settings,
        Log = entry => log.Write(entry.Severity switch
        {
            LogSeverity.Error => LogEventLevel.Error,
            LogSeverity.Warning => LogEventLevel.Warning,
            _ => LogEventLevel.Information,
        }, entry.Template, entry.Values),
    };

    try
    {
        await livestream.StartAsync(cancellationToken);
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

    return 0;

    static string? Clean(string? key) => string.IsNullOrWhiteSpace(key) ? null : key.Trim();
});

return await rootCommand.Parse(args).InvokeAsync();
