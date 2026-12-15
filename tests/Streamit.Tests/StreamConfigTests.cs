using System.Text.Json;
using Shouldly;
using Streamit.Engine;
using Streamit.Engine.Destinations;
using Streamit.Tests.Helpers;

namespace Streamit.Tests;

[TestClass]
public sealed class StreamConfigTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [TestMethod]
    public void Load_ReadsEveryValue_WithFoldersRelativeToTheFile()
    {
        var config = Load("""
            {
              // Comments and trailing commas are fine
              "folder": "videos",
              "destination": "twitch",
              "port": 5000,
              "bitrate": 6000,
              "resolution": "1920x1080",
              "fps": 30,
              "logFolder": "logs",
              "prepareFolder": "prepared",
            }
            """);

        config.ShouldBe(new StreamConfig
        {
            Folder = Path.Combine(_folder.Path, "videos"),
            Destination = StreamPlatform.Twitch,
            Port = 5000,
            Bitrate = 6000,
            Resolution = new VideoSize(1920, 1080),
            Fps = 30,
            LogFolder = Path.Combine(_folder.Path, "logs"),
            PrepareFolder = Path.Combine(_folder.Path, "prepared"),
        });
        config.GetProblem().ShouldBeNull();

        var settings = config.ToSettings();
        settings.VideoBitrateKbps.ShouldBe(6000);
        settings.Resolution.ShouldBe(new VideoSize(1920, 1080));
        settings.FrameRate.ShouldBe(30);
    }

    [TestMethod]
    [DataRow("""{ "bitrat": 6000 }""", "bitrat")]
    [DataRow("""{ "youtubeKey": "abc" }""", "youtubeKey")]
    [DataRow("""{ "resolution": "1921x1080" }""", "WIDTHxHEIGHT")]
    [DataRow("""{ "resolution": 1080 }""", "WIDTHxHEIGHT")]
    [DataRow("""{ "destination": "kick" }""", "destination")]
    [DataRow("""{ "bitrate": """, "streamit.json")]
    [DataRow("null", "holds no settings")]
    public void Load_InvalidFile_SaysWhatIsWrong(string json, string expected)
    {
        Should.Throw<InvalidDataException>(() => Load(json)).Message.ShouldContain(expected);
    }

    [TestMethod]
    public void Load_MissingFile_Throws()
    {
        Should.Throw<InvalidDataException>(() => StreamConfig.Load(_folder.PathTo("none.json"))).Message.ShouldContain("none.json");
    }

    [TestMethod]
    public void Load_ReadsWhatWasWritten()
    {
        var config = new StreamConfig { Destination = StreamPlatform.YouTube, Resolution = new(640, 360) };

        Load(JsonSerializer.Serialize(config, StreamConfigJsonContext.Default.StreamConfig)).ShouldBe(config);
    }

    [TestMethod]
    public void Over_OwnValuesWin()
    {
        var file = new StreamConfig { Folder = "file", Bitrate = 3000, Fps = 30, Port = 1, LogFolder = "log", Destination = StreamPlatform.Twitch, Resolution = new(640, 360), PrepareFolder = "prepared" };

        new StreamConfig { Folder = "given", Bitrate = 6000, PrepareFolder = "mine" }.Over(file).ShouldBe(file with { Folder = "given", Bitrate = 6000, PrepareFolder = "mine" });
        file.Over(new StreamConfig()).ShouldBe(file);
    }

    [TestMethod]
    public void GetProblem_NamesInvalidValues()
    {
        var valid = new StreamConfig { Folder = "videos" };

        valid.GetProblem().ShouldBeNull();
        new StreamConfig().GetProblem().ShouldNotBeNull().ShouldContain("folder");
        (valid with { Destination = (StreamPlatform)7 }).GetProblem().ShouldNotBeNull().ShouldContain("destination");
        (valid with { Port = 0 }).GetProblem().ShouldNotBeNull().ShouldContain("port");
        (valid with { Port = 70000 }).GetProblem().ShouldNotBeNull().ShouldContain("port");
        (valid with { Bitrate = 0 }).GetProblem().ShouldNotBeNull().ShouldContain("bitrate");
        (valid with { Bitrate = 1, Fps = 0 }).GetProblem().ShouldNotBeNull().ShouldContain("frame rate");
        (valid with { Bitrate = 1, Fps = 241 }).GetProblem().ShouldNotBeNull().ShouldContain("frame rate");
        (valid with { Fps = 30 }).GetProblem().ShouldNotBeNull().ShouldContain("need a bitrate");
        (valid with { Resolution = new VideoSize(2, 2) }).GetProblem().ShouldNotBeNull().ShouldContain("need a bitrate");
        (valid with { PrepareFolder = "prepared" }).GetProblem().ShouldBeNull();
        (valid with { PrepareFolder = "videos/prepared" }).GetProblem().ShouldNotBeNull().ShouldContain("prepare folder");
        (valid with { Folder = "/videos", PrepareFolder = "/" }).GetProblem().ShouldNotBeNull().ShouldContain("prepare folder");
        (valid with { Folder = "/videos/sub", PrepareFolder = "/videos" }).GetProblem().ShouldNotBeNull().ShouldContain("prepare folder");
    }

    [TestMethod]
    public void CreateDestination_PicksByGivenKeyThenConfigThenEnvironment()
    {
        StreamKeys none = default, both = new("yt", "tw");
        var local = new StreamConfig();
        var twitch = new StreamConfig { Destination = StreamPlatform.Twitch };
        var youTube = new StreamConfig { Destination = StreamPlatform.YouTube };

        local.CreateDestination(none, none).ShouldBe(new LocalDestination());
        (local with { Port = 5000 }).CreateDestination(none, none).ShouldBe(new LocalDestination(5000));
        local.CreateDestination(none, new(" yt ", " ")).ShouldBe(new YouTubeDestination("yt"));
        local.CreateDestination(none, new(null, "tw")).ShouldBe(new TwitchDestination("tw"));
        twitch.CreateDestination(none, both).ShouldBe(new TwitchDestination("tw"));
        youTube.CreateDestination(none, both).ShouldBe(new YouTubeDestination("yt"));
        twitch.CreateDestination(new("given", null), both).ShouldBe(new YouTubeDestination("given"));
        new StreamConfig { Destination = StreamPlatform.Local }.CreateDestination(none, both).ShouldBe(new LocalDestination());
    }

    [TestMethod]
    public void CreateDestination_AmbiguousOrMissingKeys_Throws()
    {
        StreamKeys none = default, both = new("yt", "tw");

        Should.Throw<InvalidDataException>(() => new StreamConfig().CreateDestination(both, none)).Message.ShouldContain("not both");
        Should.Throw<InvalidDataException>(() => new StreamConfig().CreateDestination(none, both)).Message.ShouldContain("not both");
        Should.Throw<InvalidDataException>(() => new StreamConfig { Destination = StreamPlatform.Twitch }.CreateDestination(none, none)).Message.ShouldContain("Twitch");
        Should.Throw<InvalidDataException>(() => new StreamConfig { Destination = StreamPlatform.YouTube }.CreateDestination(none, none)).Message.ShouldContain("YouTube");
        both.ToString().ShouldNotContain("yt");
    }

    private StreamConfig Load(string json)
    {
        var path = _folder.PathTo("streamit.json");
        File.WriteAllText(path, json);
        return StreamConfig.Load(path);
    }
}
