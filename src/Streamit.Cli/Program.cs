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
    Description = "JSON file with folder, destination, port, bitrate, resolution, fps, prepareFolder and logFolder. Options given here win over it",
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
    Description = "Folder to convert every video into ahead of time, skipping ones already converted, and then stream instead of the originals. Without it, videos are converted just in time as they play",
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
    prepareOption,
    logFolderOption,
};

rootCommand.SetAction(async (parseResult, cancellationToken) =>
{
    var configPath = parseResult.GetValue(configOption);
    StreamConfig config;
    ConversionProfile profile;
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
            PrepareFolder = parseResult.GetValue(prepareOption),
            LogFolder = parseResult.GetValue(logFolderOption),
        };
        config = configPath is null ? commandLine : commandLine.Over(StreamConfig.Load(configPath));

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

    void WriteEntry(LogEntry entry) => log.Write(entry.Severity switch
    {
        LogSeverity.Error => LogEventLevel.Error,
        LogSeverity.Warning => LogEventLevel.Warning,
        _ => LogEventLevel.Information,
    }, entry.Template, entry.Values);

    // Everything but the stream key, which the destination leaves out.
    if (configPath is not null)
        log.Information("Config file: {Config}", Path.GetFullPath(configPath));
    log.Information("Log files: {LogFolder}", logFolder);

    try
    {
        // The GPU's encoder when the machine has one; the CPU's x264 is always there as the fallback.
        var encoder = await VideoEncoder.DetectAsync(cancellationToken);
        log.Information("Encoding video with {Encoder}", encoder);

        LivestreamSettings settings;
        if (config.PrepareFolder is not { } prepareFolder)
        {
            // Converted just in time: the sender re-encodes each video as it plays, which costs CPU or GPU while streaming.
            profile = profile with { Encoder = encoder };
            settings = config.ToSettings();
            settings.Encoder = encoder;
            log.Information("Streaming {Folder} to {Destination}", folder, destination.ToString());
            log.Information("Video: converted just in time at {BitrateKbps} kbit/s, {Size}, {FrameRate}",
                profile.BitrateKbps, profile.Resolution.ToString(), $"{profile.FrameRate} fps");
        }
        else
        {
            var prepared = Path.GetFullPath(prepareFolder);
            log.Information("Converting videos in {Folder} into {Prepared}", folder, prepared);
            profile = profile with { Encoder = encoder };
            var converted = await VideoConvert.PrepareAsync(folder, prepared, profile, WriteEntry, cancellationToken);
            if (converted is 0)
                log.Information("Every video was converted already.");
            else
                log.Information("Converted {Count} videos.", converted);

            folder = prepared;
            settings = new LivestreamSettings(); // Converted videos are already in the stream's format, so they are sent unchanged
            log.Information("Streaming {Folder} to {Destination}", folder, destination.ToString());
        }

        var livestream = new Livestream
        {
            Source = new FolderSource(folder),
            Destination = destination,
            Settings = settings,
            Log = WriteEntry,
        };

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
