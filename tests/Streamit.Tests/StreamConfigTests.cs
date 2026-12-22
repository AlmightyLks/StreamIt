using System.Text.Json;
using Shouldly;
using Streamit.Engine;
using Streamit.Engine.Destinations;
using Streamit.Engine.Twitch;
using Streamit.Engine.YouTube;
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
    public void Load_UnresolvablePath_ThrowsInvalidDataException()
    {
        // A null byte in the path makes Path.GetFullPath throw ArgumentException,
        // which the load wraps in InvalidDataException.
        Should.Throw<InvalidDataException>(() => Load("""{ "folder": "videos\u0000invalid" }"""))
            .Message.ShouldContain("Could not resolve paths");
    }

    [TestMethod]
    public void Load_ReadsWhatWasWritten()
    {
        var config = new StreamConfig { Destination = StreamPlatform.YouTube, Resolution = new(640, 360) };

        Load(JsonSerializer.Serialize(config, StreamConfigJsonContext.Default.StreamConfig)).ShouldBe(config);
    }

    [TestMethod]
    public void Save_WritesWhatLoadReads()
    {
        var config = new StreamConfig
        {
            Folders = [_folder.PathTo("videos")],
            Destination = StreamPlatform.Twitch,
            Bitrate = 6000,
            Resolution = new(1920, 1080),
            Fps = 60,
            PrepareFolder = _folder.PathTo("prepared"),
        };
        var path = _folder.PathTo("saved.json");

        config.Save(path);

        var loaded = StreamConfig.Load(path);
        loaded.Folders.ShouldBe(config.Folders);
        loaded.Destination.ShouldBe(config.Destination);
        loaded.Bitrate.ShouldBe(config.Bitrate);
        loaded.Resolution.ShouldBe(config.Resolution);
        loaded.Fps.ShouldBe(config.Fps);
        loaded.PrepareFolder.ShouldBe(config.PrepareFolder);
        File.ReadAllText(path).ShouldNotContain("\"folder\":null");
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
    public void Load_FoldersAndExclusions_AreRelativeToTheFile()
    {
        var config = Load("""{ "folder": "a", "folders": ["b", "c"], "exclude": ["a/skip.mp4"] }""");

        config.AllFolders.ShouldBe([_folder.PathTo("a"), _folder.PathTo("b"), _folder.PathTo("c")]);
        config.Exclude.ShouldBe([_folder.PathTo("a/skip.mp4")]);
        config.GetProblem().ShouldBeNull();
    }

    [TestMethod]
    public void Over_GivenFolders_ReplaceAllOfTheFilesFolders()
    {
        var file = new StreamConfig { Folder = "file", Folders = ["more"], Exclude = ["file/x.mp4"] };

        var given = new StreamConfig { Folders = ["given"] }.Over(file);

        given.AllFolders.ShouldBe(["given"]);
        given.Exclude.ShouldBe(["file/x.mp4"]);
        new StreamConfig().Over(file).AllFolders.ShouldBe(["file", "more"]);
    }

    [TestMethod]
    public void GetProblem_ExclusionOutsideTheFolders_IsNamed()
    {
        var config = new StreamConfig { Folders = ["/videos", "/more"], Exclude = ["/more/a.mp4", "/elsewhere/b.mp4"] };

        config.GetProblem().ShouldNotBeNull().ShouldContain("/elsewhere/b.mp4");
        (config with { Exclude = ["/more/a.mp4"] }).GetProblem().ShouldBeNull();
        (config with { PrepareFolder = "/more/prepared" }).GetProblem().ShouldNotBeNull().ShouldContain("prepare folder");
    }

    [TestMethod]
    public void CreateSources_OnePerFolder_EachExcludingItsOwnVideos()
    {
        var config = new StreamConfig
        {
            Folder = _folder.PathTo("a") + Path.DirectorySeparatorChar,
            Folders = [_folder.PathTo("b")],
            Exclude = [_folder.PathTo("b/skip.mp4")],
        };

        var sources = config.CreateSources();

        sources.Select(source => source.Path).ShouldBe([_folder.PathTo("a"), _folder.PathTo("b")]);
        sources[0].Excluded.ShouldBeEmpty();
        sources[1].Excluded.ShouldBe([_folder.PathTo("b/skip.mp4")]);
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

    [TestMethod]
    public void DesktopImport_ReadsDesktopExport_ConvertsToStreamConfig()
    {
        var path = _folder.PathTo("desktop-export.json");
        File.WriteAllText(path, """
            {
              "destination": "Twitch",
              "sources": [
                { "folder": "videos", "enabled": true, "excluded": ["videos/bad.mp4"] },
                { "folder": null, "enabled": true, "excluded": [], "youTube": "https://youtube.com/@chan", "mode": "Download" },
                { "folder": "disabled", "enabled": false, "excluded": [] }
              ],
              "videoOrder": ["videos/a.mp4"],
              "sendUnchanged": false,
              "resolution": "1920x1080",
              "frameRate": 60,
              "bitrateKbps": 6000,
              "volume": 80,
              "resume": true,
              "convertAhead": true,
              "processedFolder": "processed",
              "loggingEnabled": true,
              "ytDlp": "tools/yt-dlp",
              "twitchTitle": "[24/7] {video}",
              "twitchChangeTitle": true,
              "twitchChangeCategory": true,
              "twitchYouTubeGames": false,
              "twitchFallback": { "id": "123", "name": "Always On" },
              "twitchVideoCategories": { "videos/a.mp4": { "id": "456", "name": "Gaming" } }
            }
            """);

        DesktopConfigImport.IsDesktopFormat(path).ShouldBeTrue();
        var result = DesktopConfigImport.Load(path);

        result.Config.Destination.ShouldBe(StreamPlatform.Twitch);
        result.Config.Folders.ShouldBe([Path.Combine(_folder.Path, "videos")]);
        result.Config.YouTube.ShouldBe(["https://youtube.com/@chan"]);
        result.Config.YouTubeMode.ShouldBe(YouTubeMode.Download);
        result.Config.Exclude.ShouldBe([Path.Combine(_folder.Path, "videos", "bad.mp4")]);
        result.Config.Bitrate.ShouldBe(6000);
        result.Config.Resolution.ShouldBe(new VideoSize(1920, 1080));
        result.Config.Fps.ShouldBe(60);
        result.Config.PrepareFolder.ShouldBe(Path.Combine(_folder.Path, "processed"));
        result.Config.YtDlp.ShouldBe(Path.Combine(_folder.Path, "tools", "yt-dlp"));
        result.Config.Twitch?.Title.ShouldBe("[24/7] {video}");
        result.Config.Twitch?.Category.ShouldBe("Always On");
        result.Config.Twitch?.YouTubeGames.ShouldBe(false);
        result.Config.Twitch?.Categories.ShouldNotBeNull();
        result.Config.Twitch!.Categories!.ShouldContainKey(Path.Combine(_folder.Path, "videos", "a.mp4"));
    }

    [TestMethod]
    public void DesktopImport_SentUnchanged_DropsQualityFields()
    {
        var path = _folder.PathTo("desktop-unchanged.json");
        File.WriteAllText(path, """
            {
              "destination": "Local",
              "sources": [{ "folder": "videos", "enabled": true, "excluded": [] }],
              "sendUnchanged": true,
              "resolution": "1920x1080",
              "frameRate": 60,
              "bitrateKbps": 6000
            }
            """);

        var result = DesktopConfigImport.Load(path);

        result.Config.Bitrate.ShouldBeNull();
        result.Config.Resolution.ShouldBeNull();
        result.Config.Fps.ShouldBeNull();
    }

    [TestMethod]
    public void DesktopImport_NativeCliFormat_NotDetectedAsDesktop()
    {
        var path = _folder.PathTo("native.json");
        File.WriteAllText(path, """{ "folders": ["videos"], "bitrate": 6000 }""");

        DesktopConfigImport.IsDesktopFormat(path).ShouldBeFalse();
    }

    [TestMethod]
    public void DesktopImport_SecretsInExport_AreReturned()
    {
        var path = _folder.PathTo("desktop-secrets.json");
        File.WriteAllText(path, """
            {
              "destination": "Twitch",
              "sources": [{ "folder": "videos", "enabled": true, "excluded": [] }],
              "secrets": {
                "streamKey": "live_123456789",
                "twitchSignIn": {
                  "accessToken": "oauth:abc123",
                  "expiresAt": "2026-06-01T00:00:00Z",
                  "refreshToken": "refresh456",
                  "userId": "12345",
                  "login": "almightyiks",
                  "displayName": "AlmightyIks"
                }
              }
            }
            """);

        var result = DesktopConfigImport.Load(path);

        result.StreamKey.ShouldBe("live_123456789");
        result.TwitchSignIn.ShouldNotBeNull();
        result.TwitchSignIn.AccessToken.ShouldBe("oauth:abc123");
        result.TwitchSignIn.RefreshToken.ShouldBe("refresh456");
        result.TwitchSignIn.Login.ShouldBe("almightyiks");
    }

    [TestMethod]
    public void DesktopImport_NoSecretsInExport_ReturnsNullSecrets()
    {
        var path = _folder.PathTo("desktop-no-secrets.json");
        File.WriteAllText(path, """
            {
              "destination": "Twitch",
              "sources": [{ "folder": "videos", "enabled": true, "excluded": [] }]
            }
            """);

        var result = DesktopConfigImport.Load(path);

        result.StreamKey.ShouldBeNull();
        result.TwitchSignIn.ShouldBeNull();
    }

    [TestMethod]
    public void DesktopImport_LoadAuto_NativeFormat_ReturnsNullSecrets()
    {
        var path = _folder.PathTo("native.json");
        File.WriteAllText(path, """{ "folders": ["videos"], "bitrate": 6000 }""");

        var result = DesktopConfigImport.LoadAuto(path);

        result.StreamKey.ShouldBeNull();
        result.TwitchSignIn.ShouldBeNull();
        result.Config.Bitrate.ShouldBe(6000);
    }

    [TestMethod]
    public void DesktopImport_MalformedJson_ThrowsInvalidData()
    {
        var path = _folder.PathTo("malformed.json");
        File.WriteAllText(path, "{ not valid json !!!");

        Should.Throw<InvalidDataException>(() => DesktopConfigImport.Load(path));
    }

    [TestMethod]
    public void DesktopImport_MissingFile_ThrowsInvalidData()
    {
        var path = _folder.PathTo("does-not-exist.json");

        Should.Throw<InvalidDataException>(() => DesktopConfigImport.Load(path));
    }

    [TestMethod]
    public void DesktopImport_IsDesktopFormat_MalformedJson_ReturnsFalse()
    {
        var path = _folder.PathTo("malformed.json");
        File.WriteAllText(path, "{ not valid json !!!");

        DesktopConfigImport.IsDesktopFormat(path).ShouldBeFalse();
    }

    [TestMethod]
    public void DesktopImport_IsDesktopFormat_MissingFile_ReturnsFalse()
    {
        var path = _folder.PathTo("does-not-exist.json");

        DesktopConfigImport.IsDesktopFormat(path).ShouldBeFalse();
    }

    [TestMethod]
    public void DesktopImport_LoadAuto_MissingFile_ThrowsInvalidData()
    {
        var path = _folder.PathTo("does-not-exist.json");

        Should.Throw<InvalidDataException>(() => DesktopConfigImport.LoadAuto(path));
    }

    [TestMethod]
    public void DesktopImport_IsDesktopFormat_JsonArray_ReturnsFalse()
    {
        var path = _folder.PathTo("array.json");
        File.WriteAllText(path, """["videos", "more"]""");

        DesktopConfigImport.IsDesktopFormat(path).ShouldBeFalse();
    }

    [TestMethod]
    public void DesktopImport_IsDesktopFormat_TruncatedAfterPropertyName_ReturnsFalse()
    {
        var path = _folder.PathTo("truncated.json");
        File.WriteAllText(path, """{"folder":""");

        DesktopConfigImport.IsDesktopFormat(path).ShouldBeFalse();
    }

    [TestMethod]
    public void DesktopImport_IsDesktopFormat_TruncatedBeforeEndObject_ReturnsFalse()
    {
        var path = _folder.PathTo("truncated.json");
        File.WriteAllText(path, """{"folder": "videos"}""".TrimEnd('}'));

        DesktopConfigImport.IsDesktopFormat(path).ShouldBeFalse();
    }

    [TestMethod]
    public void DesktopImport_IsDesktopFormat_EmptySources_ReturnsTrue()
    {
        var path = _folder.PathTo("empty-sources.json");
        File.WriteAllText(path, """{ "destination": "Twitch", "sources": [] }""");

        DesktopConfigImport.IsDesktopFormat(path).ShouldBeTrue();
    }

    [TestMethod]
    public void DesktopImport_EmptySources_LoadsAsDesktopFormat()
    {
        var path = _folder.PathTo("empty-sources.json");
        File.WriteAllText(path, """{ "destination": "Twitch", "sources": [] }""");

        var result = DesktopConfigImport.LoadAuto(path);

        result.Config.Destination.ShouldBe(StreamPlatform.Twitch);
        result.Config.Folders.ShouldBeNull();
        result.StreamKey.ShouldBeNull();
    }

    [TestMethod]
    public void DesktopImport_ExcludedWithEmptyString_SkipsNullResolution()
    {
        var path = _folder.PathTo("empty-excluded.json");
        File.WriteAllText(path, """
            {
              "destination": "Local",
              "sources": [{ "folder": "videos", "enabled": true, "excluded": ["", "videos/bad.mp4"] }]
            }
            """);

        var result = DesktopConfigImport.Load(path);

        // The empty string resolves to null and is filtered out; only the valid path remains.
        result.Config.Exclude.ShouldBe([Path.Combine(_folder.Path, "videos", "bad.mp4")]);
    }

    [TestMethod]
    public void DesktopImport_JsonNull_ThrowsInvalidData()
    {
        var path = _folder.PathTo("null.json");
        File.WriteAllText(path, "null");

        Should.Throw<InvalidDataException>(() => DesktopConfigImport.Load(path));
    }

    [TestMethod]
    public void DesktopImport_NoSourcesField_TreatedAsEmpty()
    {
        var path = _folder.PathTo("no-sources.json");
        File.WriteAllText(path, """{ "destination": "Local", "bitrateKbps": 6000 }""");

        var result = DesktopConfigImport.Load(path);

        result.Config.Folders.ShouldBeNull();
        result.Config.YouTube.ShouldBeNull();
        result.Config.Bitrate.ShouldBe(6000);
    }

    [TestMethod]
    public void DesktopImport_InvalidResolution_Ignored()
    {
        var path = _folder.PathTo("bad-resolution.json");
        File.WriteAllText(path, """
            {
              "destination": "Local",
              "sources": [{ "folder": "videos", "enabled": true, "excluded": [] }],
              "resolution": "not-a-size"
            }
            """);

        var result = DesktopConfigImport.Load(path);

        result.Config.Resolution.ShouldBeNull();
    }

    private StreamConfig Load(string json)
    {
        var path = _folder.PathTo("streamit.json");
        File.WriteAllText(path, json);
        return StreamConfig.Load(path);
    }
}
