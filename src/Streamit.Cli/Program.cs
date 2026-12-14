using System.CommandLine;
using Streamit.Engine;
using Streamit.Engine.Destinations;
using Streamit.Engine.Sources;

const string YouTubeKeyVariable = "STREAMIT_YOUTUBE_KEY";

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

var rootCommand = new RootCommand("Streams a folder of videos as one continuous livestream")
{
    folderArgument,
    portOption,
    youTubeKeyOption,
    bitrateOption,
};

rootCommand.SetAction(async (parseResult, cancellationToken) =>
{
    // Read the variable here, not as a default value, so --help never prints the key.
    var youTubeKey = parseResult.GetValue(youTubeKeyOption) ?? Environment.GetEnvironmentVariable(YouTubeKeyVariable);

    LivestreamDestination destination = string.IsNullOrWhiteSpace(youTubeKey)
        ? new LocalDestination(parseResult.GetValue(portOption))
        : new YouTubeDestination(youTubeKey.Trim());

    Console.WriteLine($"Streaming to {destination}");

    var livestream = new Livestream
    {
        Source = new FolderSource(parseResult.GetValue(folderArgument)!),
        Destination = destination,
        Settings = new LivestreamSettings
        {
            VideoBitrateKbps = parseResult.GetValue(bitrateOption),
        },
        Log = Console.WriteLine,
    };

    try
    {
        await livestream.StartAsync(cancellationToken);
    }
    catch (OperationCanceledException)
    {
        Console.WriteLine("Stopped.");
    }
});

return await rootCommand.Parse(args).InvokeAsync();
