using System.CommandLine;
using System.CommandLine.Parsing;
using System.Globalization;
using Serilog;
using Serilog.Events;
using Streamit.Engine;
using Streamit.Engine.Destinations;
using Streamit.Engine.Sources;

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

var folderArgument = new Argument<string?>("folder")
{
    Description = "Folder of videos to stream. Can also come from the config file",
    Arity = ArgumentArity.ZeroOrOne,
};

var configOption = new Option<string?>("--config")
{
    Description = "JSON file with folder, destination, port, bitrate, resolution, fps and logFolder. Options given here win over it",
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
    Description = "Video bitrate in kbit/s. Re-encodes the video live; leave out to copy the files unchanged",
    CustomParser = WholeNumber("--bitrate"),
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
    CustomParser = WholeNumber("--fps"),
};

var logFolderOption = new Option<string?>("--log-folder")
{
    Description = "Where to write log files, one per day; the newest 14 are kept",
};

var rootCommand = new RootCommand("Streams a folder of videos as one continuous livestream")
{
    folderArgument,
    configOption,
    portOption,
    youTubeKeyOption,
    twitchKeyOption,
    bitrateOption,
    resolutionOption,
    fpsOption,
    logFolderOption,
};

rootCommand.SetAction(async (parseResult, cancellationToken) =>
{
    var configPath = parseResult.GetValue(configOption);
    StreamConfig config;
    LivestreamDestination destination;
    try
    {
        var commandLine = new StreamConfig
        {
            Folder = parseResult.GetValue(folderArgument),
            Port = parseResult.GetValue(portOption),
            Bitrate = parseResult.GetValue(bitrateOption),
            Resolution = parseResult.GetValue(resolutionOption),
            Fps = parseResult.GetValue(fpsOption),
            LogFolder = parseResult.GetValue(logFolderOption),
        };
        config = configPath is null ? commandLine : commandLine.Over(StreamConfig.Load(configPath));

        if (config.GetProblem() is { } problem)
            throw new InvalidDataException(problem);

        // Keys given as options win over the environment. The variables are read here, not as
        // default values, so --help never prints a key.
        destination = config.CreateDestination(
            new(parseResult.GetValue(youTubeKeyOption), parseResult.GetValue(twitchKeyOption)),
            new(Environment.GetEnvironmentVariable(YouTubeKeyVariable), Environment.GetEnvironmentVariable(TwitchKeyVariable)));
    }
    catch (InvalidDataException e)
    {
        Console.Error.WriteLine(e.Message);
        return 1;
    }

    var folder = Path.GetFullPath(config.Folder!);
    var settings = config.ToSettings();
    var logFolder = Path.GetFullPath(config.LogFolder ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "streamit", "logs"));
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
    if (configPath is not null)
        log.Information("Config file: {Config}", Path.GetFullPath(configPath));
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
});

return await rootCommand.Parse(args).InvokeAsync();
