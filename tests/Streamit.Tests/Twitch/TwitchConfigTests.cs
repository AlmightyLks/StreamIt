using System.Net;
using Shouldly;
using Streamit.Engine;
using Streamit.Engine.Twitch;
using Streamit.Tests.Helpers;

namespace Streamit.Tests.Twitch;

[TestClass]
public sealed class TwitchConfigTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly FakeHttp _http = new();
    private readonly MemorySignInStore _store = new() { SignIn = new("a", DateTimeOffset.UtcNow.AddHours(4), "r", "7", "dev", "Dev") };

    public TestContext TestContext { get; set; } = null!;

    public void Dispose() => _folder.Dispose();

    private StreamConfig Load(string json)
    {
        var path = _folder.PathTo("streamit.json");
        File.WriteAllText(path, json);
        return StreamConfig.Load(path);
    }

    private Task<(TwitchCategories Categories, IReadOnlyList<string> Problems)> ResolveAsync(TwitchConfig config, params string[] sources)
    {
        var client = new TwitchClient(_http.Client(), "client-1");
        return config.ResolveAsync(new TwitchAuth(client, _store), client, sources, TestContext.CancellationToken);
    }

    private static string Found(string id, string name) => $$$"""{"data":[{"id":"{{{id}}}","name":"{{{name}}}"}],"pagination":{}}""";
    private const string NoneFound = """{"data":[],"pagination":{}}""";

    [TestMethod]
    public void Load_TwitchSection_ResolvesPathsAndKeepsLinks()
    {
        var config = Load("""
            {
              "twitch": {
                "title": "{video} | 24/7 reruns",
                "category": "Just Chatting",
                "youTubeGames": false,
                "categories": {
                  "Elden Ring videos": "Elden Ring",
                  "https://www.youtube.com/@somechannel": "Dark Souls III",
                  "Elden Ring videos/dlc trailer.mp4": "fallback"
                }
              }
            }
            """);

        var twitch = config.Twitch.ShouldNotBeNull();
        twitch.Title.ShouldBe("{video} | 24/7 reruns");
        twitch.Category.ShouldBe("Just Chatting");
        twitch.YouTubeGames.ShouldBe(false);
        twitch.Categories.ShouldNotBeNull().ShouldBe(new Dictionary<string, string>
        {
            [Path.Combine(_folder.Path, "Elden Ring videos")] = "Elden Ring",
            ["https://www.youtube.com/@somechannel"] = "Dark Souls III",
            [Path.Combine(_folder.Path, "Elden Ring videos", "dlc trailer.mp4")] = "fallback",
        }, ignoreOrder: true);
        twitch.IsUsed.ShouldBeTrue();
    }

    [TestMethod]
    public void Over_TitleGiven_WinsOverTheFilesButKeepsItsCategories()
    {
        var file = new StreamConfig { Twitch = new TwitchConfig { Title = "file", Categories = new() { ["/a"] = "A" } } };

        var merged = new StreamConfig { Twitch = new TwitchConfig { Title = "given" } }.Over(file).Twitch.ShouldNotBeNull();

        merged.Title.ShouldBe("given");
        merged.Categories.ShouldBe(file.Twitch.Categories);
    }

    [TestMethod]
    public void IsUsed_NothingGiven_IsFalse() =>
        new TwitchConfig { YouTubeGames = true }.IsUsed.ShouldBeFalse();

    [TestMethod]
    public async Task ResolveAsync_SortsSourcesAndVideos_AndDefaultsTheFallback()
    {
        _http.Answer(HttpStatusCode.OK, Found("1", "Always On"))
             .Answer(HttpStatusCode.OK, Found("2", "Elden Ring"));
        var config = new TwitchConfig { Categories = new() { ["/elden"] = "elden ring", ["/elden/trailer.mp4"] = "Fallback" } };

        var (categories, problems) = await ResolveAsync(config, "/elden");

        problems.ShouldBeEmpty();
        var resolved = categories.ShouldNotBeNull();
        resolved.Fallback.ShouldBe(new TwitchCategory("1", "Always On"));
        resolved.BySource.ShouldBe(new Dictionary<string, TwitchCategory> { ["/elden"] = new("2", "Elden Ring") });
        resolved.ByVideo.ShouldBe(new Dictionary<string, TwitchCategory?> { ["/elden/trailer.mp4"] = null });
    }

    [TestMethod]
    public async Task ResolveAsync_VideoWithItsOwnCategory_IsKeptByVideo()
    {
        _http.Answer(HttpStatusCode.OK, Found("1", "Always On"))
             .Answer(HttpStatusCode.OK, Found("2", "Elden Ring"));
        var config = new TwitchConfig { Categories = new() { ["/videos/boss.mp4"] = "Elden Ring" } };

        var (categories, _) = await ResolveAsync(config, "/videos");

        categories.BySource.ShouldBeEmpty();
        categories.ByVideo.ShouldBe(new Dictionary<string, TwitchCategory?> { ["/videos/boss.mp4"] = new("2", "Elden Ring") });
    }

    [TestMethod]
    public async Task ResolveAsync_FolderWrittenWithATrailingSlash_IsKeptUnderTheSourcesOwnPath()
    {
        _http.Answer(HttpStatusCode.OK, Found("1", "Always On"))
             .Answer(HttpStatusCode.OK, Found("2", "Elden Ring"));
        var config = new TwitchConfig { Categories = new() { ["/elden/"] = "Elden Ring" } };

        var (categories, _) = await ResolveAsync(config, "/elden");

        categories.BySource.ShouldBe(new Dictionary<string, TwitchCategory> { ["/elden"] = new("2", "Elden Ring") });
    }

    [TestMethod]
    public async Task ResolveAsync_UnknownName_IsAProblemWithTheClosestNames_AndLeftOut()
    {
        _http.Answer(HttpStatusCode.OK, Found("1", "Always On"))
             .Answer(HttpStatusCode.OK, NoneFound)
             .Answer(HttpStatusCode.OK, """{"data":[{"id":"5","name":"Elden Ring"},{"id":"6","name":"Elden Ring Nightreign"}],"pagination":{}}""");
        var config = new TwitchConfig { Categories = new() { ["/elden"] = "Eldenring" } };

        var (categories, problems) = await ResolveAsync(config, "/elden");

        problems.ShouldBe(["Twitch has no category named \"Eldenring\"; closest: Elden Ring, Elden Ring Nightreign"]);
        categories.ShouldNotBeNull().BySource.ShouldBeEmpty();
    }

    [TestMethod]
    public async Task ResolveAsync_UnknownFallback_FallsBackToAlwaysOn()
    {
        _http.Answer(HttpStatusCode.OK, NoneFound)
             .Answer(HttpStatusCode.OK, NoneFound)
             .Answer(HttpStatusCode.OK, Found("1", "Always On"));

        var (categories, problems) = await ResolveAsync(new TwitchConfig { Category = "Just Chating" });

        categories.ShouldNotBeNull().Fallback.ShouldBe(new TwitchCategory("1", "Always On"));
        problems.Single().ShouldStartWith("Twitch has no category named \"Just Chating\"");
    }

    [TestMethod]
    public async Task ResolveAsync_TwitchDown_Throws()
    {
        _http.Answer(HttpStatusCode.ServiceUnavailable);

        (await Should.ThrowAsync<TwitchException>(() => ResolveAsync(new TwitchConfig { Title = "{video}" })))
            .Failure.ShouldBe(TwitchFailure.Unreachable);
    }

    [TestMethod]
    public void ToSettings_CarriesTheTitleAndTheYouTubeSwitch()
    {
        var categories = new TwitchCategories(new("1", "Always On"), new Dictionary<string, TwitchCategory>(), new Dictionary<string, TwitchCategory?>());

        new TwitchConfig { Title = "{video}", YouTubeGames = false }.ToSettings(categories)
            .ShouldBe(new TwitchSettings("{video}", categories, UseYouTubeGames: false));
    }
}
