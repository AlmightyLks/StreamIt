using System.CommandLine;
using Streamit.Engine;
using Streamit.Engine.Control;

/// <summary>The commands that look after a stream already running on this machine: status, skip and stop.</summary>
internal static class ControlCommands
{
    public const string DefaultName = "streamit";

    /// <summary>Where Streamit keeps its own files, the running streams' sockets among them.</summary>
    public static string DataFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "streamit");

    public static Option<string> NameOption(string description)
    {
        var option = new Option<string>("--name") { Description = description, DefaultValueFactory = _ => DefaultName };
        option.Validators.Add(result =>
        {
            if (result.Tokens is [var name] && !ControlSocket.IsValidName(name.Value))
                result.AddError("--name takes up to 32 letters, digits, - and _.");
        });
        return option;
    }

    public static IEnumerable<Command> Create() =>
    [
        Create(ControlSocket.Status, "Show what the running stream is doing", reply => Describe(reply.Status!)),
        Create(ControlSocket.Skip, "End the video on air and play the next one", _ => "Skipped."),
        Create(ControlSocket.Stop, "End the running stream", _ => "Stopped."),
    ];

    private static Command Create(string name, string description, Func<ControlReply, string> describe)
    {
        var nameOption = NameOption("Which stream, when several run: the name its run command was given");
        var command = new Command(name, description) { nameOption };
        command.SetAction(async (parseResult, cancellationToken) =>
        {
            var stream = parseResult.GetValue(nameOption)!;
            try
            {
                var reply = await ControlClient.SendAsync(ControlSocket.PathFor(DataFolder, stream), name, cancellationToken);
                if (reply is { Error: null })
                {
                    Console.WriteLine(describe(reply));
                    return 0;
                }

                Console.Error.WriteLine(reply?.Error ?? (stream is DefaultName ? "No stream is running." : $"No stream named {stream} is running."));
            }
            catch (IOException e)
            {
                Console.Error.WriteLine(e.Message);
            }

            return 1;
        });
        return command;
    }

    private static string Describe(StreamStatus status)
    {
        var state = status.State switch
        {
            null => "Getting the videos ready",
            StreamState.Live => "Good",
            StreamState.WaitingForVideo => "Waiting for video",
            StreamState.Halted => "No data",
            { } other => other.ToString(),
        };

        List<string> lines = [$"{state}{(status.Uptime is { } uptime ? $", up {Time(uptime)}" : "")}, to {status.Destination}"];
        if (status.IsDownloadTooSlow)
            lines.Add("Slow download: YouTube sends the video slower than it has to go out.");
        if (status.NowPlaying is { } playing)
            lines.Add($"Now:   {playing} ({Time(status.Position ?? default)}{(status.Length is { } length ? $" / {Time(length)}" : "")})");
        if (status.Next is { } next)
            lines.Add($"Next:  {next}");
        if (status is { BitrateKbps: { } bitrate, FrameRate: { } frameRate })
            lines.Add(FormattableString.Invariant($"{bitrate:0} kbit/s, {frameRate:0} fps, {status.DroppedFrames ?? 0} dropped"));
        if (status.TwitchTitle is not null || status.TwitchCategory is not null)
            lines.Add($"Twitch: {string.Join(" · ", new[] { status.TwitchTitle, status.TwitchCategory }.OfType<string>())}");
        if (status.TwitchProblem is { } problem)
            lines.Add($"Twitch: {problem}");
        return string.Join(Environment.NewLine, lines);
    }

    private static string Time(TimeSpan time) => time switch
    {
        { Days: > 0 } => $@"{time.Days} d {time:hh\:mm\:ss}",
        { Hours: > 0 } => time.ToString(@"h\:mm\:ss"),
        _ => time.ToString(@"m\:ss"),
    };
}
