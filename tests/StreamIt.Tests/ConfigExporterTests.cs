using System.Text.Json;
using Shouldly;
using StreamIt.Desktop.Services;
using StreamIt.Engine.Twitch;
using StreamIt.Tests.Helpers;

namespace StreamIt.Tests;

[TestClass]
public sealed class ConfigExporterTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [TestMethod]
    public void RelativizePaths_InsideBaseDir_BecomesRelative()
    {
        var videos = _folder.PathTo("videos");
        var settings = new AppSettings
        {
            Sources = [new SavedSource(videos, true, [])],
        };

        var result = ConfigExporter.RelativizePaths(settings, _folder.Path);

        result.Sources![0].Folder.ShouldBe("videos");
    }

    [TestMethod]
    public void RelativizePaths_OutsideBaseDir_StaysAbsolute()
    {
        var outside = Path.GetFullPath(Path.Combine(_folder.Path, "..", "outside-videos"));
        var settings = new AppSettings
        {
            Sources = [new SavedSource(outside, true, [])],
        };

        var result = ConfigExporter.RelativizePaths(settings, _folder.Path);

        result.Sources![0].Folder.ShouldBe(outside);
    }

    [TestMethod]
    public void RelativizePaths_YtDlp_LeftAlone()
    {
        var settings = new AppSettings { YtDlp = "/usr/bin/yt-dlp" };

        var result = ConfigExporter.RelativizePaths(settings, _folder.Path);

        result.YtDlp.ShouldBe("/usr/bin/yt-dlp");
    }

    [TestMethod]
    public void ResolvePaths_Relative_BecomesAbsolute()
    {
        var settings = new AppSettings
        {
            Sources = [new SavedSource("videos", true, ["videos/bad.mp4"])],
        };

        var result = ConfigExporter.ResolvePaths(settings, _folder.Path);

        result.Sources![0].Folder.ShouldBe(_folder.PathTo("videos"));
        result.Sources![0].Excluded[0].ShouldBe(_folder.PathTo("videos/bad.mp4"));
    }

    [TestMethod]
    public void ResolvePaths_Absolute_LeftAlone()
    {
        var absolute = _folder.PathTo("videos");
        var settings = new AppSettings
        {
            Sources = [new SavedSource(absolute, true, [])],
        };

        var result = ConfigExporter.ResolvePaths(settings, "/somewhere/else");

        result.Sources![0].Folder.ShouldBe(absolute);
    }

    [TestMethod]
    public void RelativizeThenResolve_RoundTrips()
    {
        var videos = _folder.PathTo("videos");
        var original = new AppSettings
        {
            Sources = [new SavedSource(videos, true, [_folder.PathTo("videos/bad.mp4")])],
            ProcessedFolder = _folder.PathTo("processed"),
        };

        var relativized = ConfigExporter.RelativizePaths(original, _folder.Path);
        var resolved = ConfigExporter.ResolvePaths(relativized, _folder.Path);

        resolved.Sources![0].Folder.ShouldBe(original.Sources![0].Folder);
        resolved.Sources![0].Excluded[0].ShouldBe(original.Sources![0].Excluded[0]);
        resolved.ProcessedFolder.ShouldBe(original.ProcessedFolder);
    }

    [TestMethod]
    public void RelativizePaths_TwitchVideoCategories_KeysRelativized()
    {
        var videoPath = _folder.PathTo("videos/a.mp4");
        var settings = new AppSettings
        {
            TwitchVideoCategories = new Dictionary<string, TwitchCategory?>
            {
                [videoPath] = new TwitchCategory("123", "Gaming"),
            },
        };

        var result = ConfigExporter.RelativizePaths(settings, _folder.Path);

        result.TwitchVideoCategories!.Keys.Single().ShouldBe(Path.Combine("videos", "a.mp4"));
    }

    [TestMethod]
    public void VideoOrder_NewFormat_RoundTrips()
    {
        var path = _folder.PathTo("config.json");
        var settings = new AppSettings
        {
            VideoOrder =
            [
                new VideoOrderEntry(0, "index (1).mp4"),
                new VideoOrderEntry(1, "x64_qHDUbew"),
                new VideoOrderEntry(-1, "/home/user/manual.mp4"),
            ],
        };

        ConfigExporter.Write(settings, path);
        var parsed = ConfigExporter.Read(path);

        parsed.VideoOrder!.Length.ShouldBe(3);
        parsed.VideoOrder[0].ShouldBe(new VideoOrderEntry(0, "index (1).mp4"));
        parsed.VideoOrder[1].ShouldBe(new VideoOrderEntry(1, "x64_qHDUbew"));
        parsed.VideoOrder[2].ShouldBe(new VideoOrderEntry(-1, "/home/user/manual.mp4"));
    }

    [TestMethod]
    public void VideoOrder_LegacyStringArray_ReadsAsSourceMinusOne()
    {
        var path = _folder.PathTo("legacy.json");
        File.WriteAllText(path, """
            {
              "videoOrder": [
                "/home/wholesome/Videos/test/index (1).mp4",
                "https://www.youtube.com/watch?v=x64_qHDUbew"
              ]
            }
            """);

        var parsed = ConfigExporter.Read(path);

        parsed.VideoOrder!.Length.ShouldBe(2);
        parsed.VideoOrder[0].ShouldBe(new VideoOrderEntry(-1, "/home/wholesome/Videos/test/index (1).mp4"));
        parsed.VideoOrder[1].ShouldBe(new VideoOrderEntry(-1, "https://www.youtube.com/watch?v=x64_qHDUbew"));
    }

    [TestMethod]
    public void VideoOrder_Null_RoundTrips()
    {
        var path = _folder.PathTo("config.json");
        var settings = new AppSettings { VideoOrder = null };

        ConfigExporter.Write(settings, path);
        var parsed = ConfigExporter.Read(path);

        parsed.VideoOrder.ShouldBeNull();
    }

    [TestMethod]
    public async Task CreateAsync_WithoutSecrets_ReturnsSettingsUnchanged()
    {
        var keychain = new Keychain();
        var twitchStore = new MockTwitchSignInStore();
        var settings = new AppSettings { Destination = "Twitch" };

        var result = await ConfigExporter.CreateAsync(settings, keychain, twitchStore, includeSecrets: false);

        result.Secrets.ShouldBeNull();
        result.Destination.ShouldBe("Twitch");
    }

    [TestMethod]
    public async Task CreateAsync_WithSecrets_IncludesStreamKeyAndSignIn()
    {
        var keychain = await TestKeychain.UsableAsync();
        var signIn = new TwitchSignIn(
            AccessToken: "oauth:abc",
            ExpiresAt: DateTimeOffset.UtcNow.AddHours(1),
            RefreshToken: "refresh123",
            UserId: "12345",
            Login: "testuser",
            DisplayName: "Test User");
        var twitchStore = new MockTwitchSignInStore(signIn);

        var key = $"test-{Guid.NewGuid():N}";
        await keychain.SetAsync("Twitch", "stream-key-123");

        var settings = new AppSettings { Destination = "Twitch" };
        var result = await ConfigExporter.CreateAsync(settings, keychain, twitchStore, includeSecrets: true);

        result.Secrets.ShouldNotBeNull();
        result.Secrets.StreamKey.ShouldBe("stream-key-123");
        result.Secrets.TwitchSignIn.ShouldBe(signIn);

        await keychain.DeleteAsync("Twitch");
    }

    [TestMethod]
    public async Task CreateAsync_WithSecrets_NoDestination_NoStreamKey()
    {
        var keychain = new Keychain();
        var twitchStore = new MockTwitchSignInStore();
        var settings = new AppSettings { Destination = null };

        var result = await ConfigExporter.CreateAsync(settings, keychain, twitchStore, includeSecrets: true);

        result.Secrets.ShouldNotBeNull();
        result.Secrets.StreamKey.ShouldBeNull();
    }

    [TestMethod]
    public async Task CreateAsync_WithSecrets_NoSignIn_NullTwitchSignIn()
    {
        var keychain = new Keychain();
        var twitchStore = new MockTwitchSignInStore(null);
        var settings = new AppSettings { Destination = "Twitch" };

        var result = await ConfigExporter.CreateAsync(settings, keychain, twitchStore, includeSecrets: true);

        result.Secrets.ShouldNotBeNull();
        result.Secrets.TwitchSignIn.ShouldBeNull();
    }

    [TestMethod]
    public void AppSettings_SaveThenLoad_RoundTrips()
    {
        var settings = new AppSettings
        {
            Destination = "Twitch",
            Sources = [new SavedSource("/videos", true, ["/videos/bad.mp4"])],
            VideoOrder = [new VideoOrderEntry(0, "a.mp4")],
            BitrateKbps = 6000,
            SendUnchanged = false,
        };

        // Save writes to the fixed local app data path; verify Load reads it back.
        // We test the serialization round-trip through ConfigExporter instead,
        // since AppSettings.Save uses a fixed path we don't want to clobber.
        var path = _folder.PathTo("settings.json");
        ConfigExporter.Write(settings, path);
        var loaded = ConfigExporter.Read(path);

        loaded.Destination.ShouldBe(settings.Destination);
        loaded.Sources![0].Folder.ShouldBe(settings.Sources![0].Folder);
        loaded.VideoOrder![0].ShouldBe(settings.VideoOrder![0]);
        loaded.BitrateKbps.ShouldBe(settings.BitrateKbps);
    }

    [TestMethod]
    public void Read_MalformedJson_Throws()
    {
        var path = _folder.PathTo("bad.json");
        File.WriteAllText(path, "{ not valid json");

        Should.Throw<JsonException>(() => ConfigExporter.Read(path));
    }

    [TestMethod]
    public void Read_MissingFile_Throws()
    {
        Should.Throw<FileNotFoundException>(() =>
            ConfigExporter.Read(_folder.PathTo("nonexistent.json")));
    }

    [TestMethod]
    public void Read_NullJson_Throws()
    {
        var path = _folder.PathTo("null.json");
        File.WriteAllText(path, "null");

        Should.Throw<InvalidDataException>(() => ConfigExporter.Read(path));
    }
}

/// <summary>A minimal in-memory ITwitchSignInStore for tests.</summary>
internal sealed class MockTwitchSignInStore(TwitchSignIn? signIn = null) : ITwitchSignInStore
{
    public Task<TwitchSignIn?> LoadAsync(CancellationToken ct) => Task.FromResult(signIn);

    public Task SaveAsync(TwitchSignIn signIn, CancellationToken ct) => Task.CompletedTask;

    public Task DeleteAsync(CancellationToken ct) => Task.CompletedTask;

    public Task<IAsyncDisposable> LockAsync(CancellationToken ct) =>
        Task.FromResult<IAsyncDisposable>(new NoopDisposable());

    private sealed class NoopDisposable : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
