using System.CommandLine;
using System.Globalization;
using Serilog;
using Serilog.Events;
using StreamIt.Engine;
using StreamIt.Engine.Destinations;
using StreamIt.Engine.Sources;
using StreamIt.Engine.YouTube;

/// <summary>
/// The Milestone 3 commands: prepare (convert ahead and exit), init (write a config file
/// interactively) and service install (run as a systemd service).
/// </summary>
internal static class Milestone3Commands
{
    public static IEnumerable<Command> Create()
    {
        yield return CreatePrepare();
        yield return CreateInit();
        yield return CreateService();
    }

    // ----------------------------------------------------------------
    // prepare: convert every video and exit, without streaming
    // ----------------------------------------------------------------

    private static Command CreatePrepare()
    {
        var folderArgument = new Argument<string[]>("folders")
        {
            Description = "Folders of videos to process, played one after another. Can also come from the config file",
            Arity = ArgumentArity.ZeroOrMore,
        };

        var configOption = new Option<string?>("--config")
        {
            Description = "JSON file with folder, folders, bitrate, resolution, fps and prepareFolder",
        };

        var bitrateOption = new Option<int?>("--bitrate")
        {
            Description = "Video bitrate in kbit/s. Default: 6000",
            CustomParser = result =>
            {
                if (int.TryParse(result.Tokens.Single().Value, out var number))
                    return number;
                result.AddError("--bitrate must be a whole number.");
                return null;
            },
        };

        var resolutionOption = new Option<VideoSize?>("--resolution")
        {
            Description = "Output size, like 1920x1080. Default: 1920x1080",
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
            CustomParser = result =>
            {
                if (int.TryParse(result.Tokens.Single().Value, out var number))
                    return number;
                result.AddError("--fps must be a whole number.");
                return null;
            },
        };

        var prepareOption = new Option<string?>("--prepare")
        {
            Description = "Folder to process every video into. Required unless the config file gives prepareFolder",
        };

        var logFolderOption = new Option<string?>("--log-folder")
        {
            Description = "Where to write log files, one per day; the newest 14 are kept",
        };

        var command = new Command("prepare", "Process every video ahead of time, then exit without streaming")
        {
            folderArgument, configOption, bitrateOption, resolutionOption, fpsOption, prepareOption, logFolderOption,
        };

        command.SetAction(async (parseResult, cancellationToken) =>
        {
            StreamConfig config;
            ConversionProfile profile;
            try
            {
                var configPath = parseResult.GetValue(configOption);
                var commandLine = new StreamConfig
                {
                    Folders = parseResult.GetValue(folderArgument) is { Length: > 0 } folders ? [.. folders.Select(Path.GetFullPath)] : null,
                    Bitrate = parseResult.GetValue(bitrateOption),
                    Resolution = parseResult.GetValue(resolutionOption),
                    Fps = parseResult.GetValue(fpsOption),
                    PrepareFolder = parseResult.GetValue(prepareOption),
                    LogFolder = parseResult.GetValue(logFolderOption),
                };
                config = configPath is null ? commandLine : commandLine.Over(DesktopConfigImport.LoadAuto(configPath).Config);
                config = config with
                {
                    Bitrate = config.Bitrate ?? 6000,
                    Resolution = config.Resolution ?? new VideoSize(1920, 1080),
                    Fps = config.Fps ?? 30,
                };

                if (config.PrepareFolder is null)
                    throw new InvalidDataException("Give a folder to process into with --prepare, or as \"prepareFolder\" in the config file.");
                if (config.GetProblem() is { } problem)
                    throw new InvalidDataException(problem);

                profile = new(config.Resolution!.Value, config.Fps!.Value, config.Bitrate!.Value);
            }
            catch (InvalidDataException e)
            {
                Console.Error.WriteLine(e.Message);
                return 1;
            }

            var dataFolder = ControlCommands.DataFolder;
            var logFolder = Path.GetFullPath(config.LogFolder ?? Path.Combine(dataFolder, "logs"));
            using var log = new LoggerConfiguration()
                .WriteTo.Console(outputTemplate: "{Timestamp:HH:mm:ss} {Level:u3} {Message:lj}{NewLine}", formatProvider: CultureInfo.InvariantCulture)
                .WriteTo.File(Path.Combine(logFolder, "streamit-.log"),
                    outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} {Level:u3} {Message:lj}{NewLine}",
                    formatProvider: CultureInfo.InvariantCulture,
                    rollingInterval: RollingInterval.Day, rollOnFileSizeLimit: true,
                    fileSizeLimitBytes: 10 * 1024 * 1024, retainedFileCountLimit: 14)
                .CreateLogger();

            void WriteEntry(LogEntry entry) => log.Write(entry.Severity switch
            {
                LogSeverity.Error => LogEventLevel.Error,
                LogSeverity.Warning => LogEventLevel.Warning,
                _ => LogEventLevel.Information,
            }, entry.Template, entry.Values);

            try
            {
                var encoder = await VideoEncoder.DetectAsync(cancellationToken);
                log.Information("Encoding video with {Encoder}", encoder);
                profile = profile with { Encoder = encoder };

                var sources = config.CreateSources();
                var prepared = Path.GetFullPath(config.PrepareFolder!);
                var outputs = sources.Count is 1 ? [prepared] : PreparedFolders(prepared, sources);

                var totalConverted = 0;
                for (var i = 0; i < sources.Count; i++)
                {
                    log.Information("Processing videos in {Folder} into {Prepared}", sources[i].Path, outputs[i]);
                    var result = await VideoConvert.PrepareAsync(sources[i], outputs[i], profile, WriteEntry, cancellationToken);
                    totalConverted += result.Converted;
                    log.Information(result.Converted is 0 ? "Every video was processed already." : "Processed {Count} videos.", result.Converted);
                }

                log.Information("Done. {Count} videos processed.", totalConverted);
                return 0;
            }
            catch (OperationCanceledException)
            {
                log.Information("Stopped.");
                return 1;
            }
            catch (Exception e)
            {
                log.Fatal("Preparing stopped unexpectedly: {Error}", e.Message);
                return 1;
            }
        });

        return command;
    }

    // ----------------------------------------------------------------
    // init: ask for the basics and write the config file
    // ----------------------------------------------------------------

    private static Command CreateInit()
    {
        var outputOption = new Option<string?>("--output")
        {
            Description = "Where to write the config file. Default: streamit.json in the current folder",
        };

        var command = new Command("init", "Ask for the basics and write a config file") { outputOption };

        command.SetAction(parseResult =>
        {
            var output = Path.GetFullPath(parseResult.GetValue(outputOption) ?? "streamit.json");
            if (File.Exists(output))
            {
                Console.Error.WriteLine($"{output} exists already. Choose another path with --output.");
                return 1;
            }

            try
            {
                var config = AskForConfig();
                config.Save(output);
                Console.WriteLine($"Wrote {output}. Stream with: streamit run --config {output}");
                return 0;
            }
            catch (OperationCanceledException)
            {
                Console.Error.WriteLine("Cancelled.");
                return 1;
            }
        });

        return command;
    }

    private static StreamConfig AskForConfig()
    {
        string? Ask(string question, string? fallback = null)
        {
            Console.Write($"{question}{(fallback is null ? "" : $" [{fallback}]")}: ");
            var answer = Console.ReadLine()?.Trim();
            return string.IsNullOrEmpty(answer) ? fallback : answer;
        }

        // Folders
        Console.WriteLine("Videos to stream. Give a folder path; leave blank to finish.");
        List<string> folders = [];
        while (true)
        {
            var folder = Ask(folders.Count is 0 ? "Folder" : "Another folder (blank to finish)");
            if (folder is null)
                break;
            if (!Directory.Exists(folder))
            {
                Console.WriteLine($"  {folder} does not exist.");
                continue;
            }
            folders.Add(Path.GetFullPath(folder));
        }

        if (folders.Count is 0)
            throw new InvalidDataException("At least one folder is needed.");

        // Destination
        var destination = Ask("Destination: local, youtube or twitch", "local")!.ToLowerInvariant() switch
        {
            "youtube" => StreamPlatform.YouTube,
            "twitch" => StreamPlatform.Twitch,
            _ => StreamPlatform.Local,
        };

        // Quality
        var bitrate = int.TryParse(Ask("Bitrate in kbit/s", "6000"), out var b) ? b : 6000;
        var resolutionText = Ask("Resolution, like 1920x1080", "1920x1080")!;
        VideoSize.TryParse(resolutionText, out var resolution);
        var fps = int.TryParse(Ask("Frame rate", "30"), out var f) ? f : 30;

        // Prepare folder
        var prepareFolder = Ask("Folder to process videos into ahead of time (blank to process just in time)");

        return new StreamConfig
        {
            Folders = [.. folders],
            Destination = destination,
            Bitrate = bitrate,
            Resolution = resolution,
            Fps = fps,
            PrepareFolder = prepareFolder,
        };
    }

    // ----------------------------------------------------------------
    // service install: run as a systemd service
    // ----------------------------------------------------------------

    private static Command CreateService()
    {
        var installCommand = new Command("install", "Run as a systemd service, started at boot and after a crash");

        var configOption = new Option<string>("--config")
        {
            Description = "JSON config file the service streams with. Required",
        };

        var nameOption = ControlCommands.NameOption("What to call the service and its stream");

        installCommand.Add(configOption);
        installCommand.Add(nameOption);

        installCommand.SetAction(parseResult =>
        {
            if (!OperatingSystem.IsLinux())
            {
                Console.Error.WriteLine("service install is only supported on Linux (systemd).");
                return 1;
            }

            var configPath = Path.GetFullPath(parseResult.GetValue(configOption)!);
            if (!File.Exists(configPath))
            {
                Console.Error.WriteLine($"{configPath} does not exist. Create it with: streamit init");
                return 1;
            }

            var name = parseResult.GetValue(nameOption)!;
            var executable = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "streamit");

            // When running via `dotnet streamit.dll` (development), ProcessPath is the dotnet host;
            // the service needs the DLL path as argument. A published AOT binary is used directly.
            var execStart = Path.GetFileNameWithoutExtension(executable) is "dotnet"
                ? $"{executable} {Environment.GetCommandLineArgs()[0]}"
                : executable;

            var serviceFile = $"/etc/systemd/system/streamit-{name}.service";

            var unit = $"""
                [Unit]
                Description=StreamIt stream '{name}'
                After=network-online.target
                Wants=network-online.target

                [Service]
                Type=simple
                ExecStart={execStart} run --config {configPath} --name {name}
                Restart=always
                RestartSec=10
                User={Environment.UserName}

                [Install]
                WantedBy=multi-user.target
                """;

            try
            {
                File.WriteAllText(serviceFile, unit);
                Console.WriteLine($"Wrote {serviceFile}");
                Console.WriteLine();
                Console.WriteLine("Now run:");
                Console.WriteLine($"  sudo systemctl daemon-reload");
                Console.WriteLine($"  sudo systemctl enable --now streamit-{name}");
                Console.WriteLine();
                Console.WriteLine("Stream keys are read from the environment. Set them in the service file");
                Console.WriteLine("or in /etc/environment before starting the service.");
                return 0;
            }
            catch (UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Cannot write {serviceFile}. Run with sudo, or write it yourself:");
                Console.Error.WriteLine();
                Console.Error.WriteLine(unit);
                return 1;
            }
        });

        var serviceCommand = new Command("service", "Run StreamIt as a system service") { installCommand };
        return serviceCommand;
    }

    // A folder per source inside the prepare folder, named after the source's folder, with a number
    // added when two share a name. Same logic as in Program.cs.
    private static string[] PreparedFolders(string prepared, IReadOnlyList<FolderSource> sources)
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
}
