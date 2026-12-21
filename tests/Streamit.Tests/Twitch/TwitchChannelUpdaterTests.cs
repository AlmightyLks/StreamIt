using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Streamit.Engine;
using Streamit.Engine.Twitch;
using Streamit.Tests.Helpers;

namespace Streamit.Tests.Twitch;

[TestClass]
public sealed class TwitchChannelUpdaterTests : IAsyncDisposable
{
    private static readonly TwitchCategory AlwaysOn = new("1", "Always On");
    private static readonly TwitchCategory EldenRing = new("2", "Elden Ring");
    private static readonly TwitchCategory Gta = new("4", "Grand Theft Auto V");

    private readonly FakeHttp _http = new();
    private readonly MemorySignInStore _store = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero));
    private readonly ConcurrentQueue<LogEntry> _log = new();
    private readonly TwitchAuth _auth;
    private readonly TwitchChannelUpdater _updater;

    public TwitchChannelUpdaterTests()
    {
        var client = new TwitchClient(_http.Client(), "client-1");
        _auth = new TwitchAuth(client, _store, _time);
        _store.SignIn = new TwitchSignIn("a", _time.GetUtcNow().AddHours(4), "r", "7", "dev", "Dev");
        _updater = new TwitchChannelUpdater(_auth, client, Settings, Describe, _log.Enqueue, _time);
    }

    public TestContext TestContext { get; set; } = null!;

    public ValueTask DisposeAsync() => _updater.DisposeAsync();

    private static TwitchSettings Settings => new("{video} | 24/7", new TwitchCategories(
        AlwaysOn,
        new Dictionary<string, TwitchCategory> { ["/elden"] = EldenRing },
        new Dictionary<string, TwitchCategory?>()));

    /// <summary>Whether each video described was asked for with its YouTube game.</summary>
    private readonly ConcurrentQueue<bool> _askedForGame = new();

    // Videos in /elden are Elden Ring; "gta" is a YouTube video with a game; anything else has no category.
    private Task<VideoInfo> Describe(string video, bool withGame, CancellationToken ct)
    {
        _askedForGame.Enqueue(withGame);
        return Task.FromResult(video switch
        {
            "broken" => throw new IOException("The disk went away."),
            "gta" => new VideoInfo("gta", "Heist", "https://www.youtube.com/@x", "x", YouTubeGame: withGame ? "Grand Theft Auto V" : null),
            _ => new VideoInfo(video, Path.GetFileNameWithoutExtension(video), Path.GetDirectoryName(video), "folder"),
        });
    }

    private async Task WaitForRequestsAsync(int count)
    {
        for (var i = 0; i < 200 && _http.Requests.Count < count; i++)
            await Task.Delay(10, TestContext.CancellationToken);
        _http.Requests.Count.ShouldBe(count);
    }

    // Lets background work run, then checks nothing more was sent.
    private async Task NothingMoreAsync(int count)
    {
        await Task.Delay(200, TestContext.CancellationToken);
        _http.Requests.Count.ShouldBe(count);
    }

    private string[] Patches => [.. _http.Requests.Where(request => request.Method == HttpMethod.Patch).Select(request => request.Body!)];

    [TestMethod]
    public async Task OnAir_SetsTitleAndCategory()
    {
        _http.Answer(HttpStatusCode.NoContent);

        _updater.OnAir("/elden/boss.mp4");

        await WaitForRequestsAsync(1);
        Patches.ShouldBe(["""{"title":"boss | 24/7","game_id":"2"}"""]);
        _http.Requests[0].Uri.Query.ShouldBe("?broadcaster_id=7");
        await NothingMoreAsync(1);
        _updater.Last.ShouldBe(new TwitchUpdate("boss | 24/7", EldenRing, null));
        _log.ShouldContain(entry => entry.ToString() == "Twitch: title set to boss | 24/7, category Elden Ring");
    }

    [TestMethod]
    public async Task OnAir_OnlyTheCategoryDiffers_SendsOnlyIt()
    {
        _http.Answer(HttpStatusCode.NoContent).Answer(HttpStatusCode.NoContent);
        _updater.OnAir("/elden/boss.mp4");
        await WaitForRequestsAsync(1);

        _updater.OnAir("/other/boss.mp4");

        await WaitForRequestsAsync(2);
        Patches[1].ShouldBe("""{"game_id":"1"}""");
    }

    [TestMethod]
    public async Task OnAir_NothingDiffers_SendsNothing()
    {
        _http.Answer(HttpStatusCode.NoContent);
        _updater.OnAir("/elden/boss.mp4");
        await WaitForRequestsAsync(1);

        _updater.OnAir("/elden/boss.mp4");

        await NothingMoreAsync(1);
    }

    [TestMethod]
    public async Task OnAir_YouTubeGame_IsFoundOnTwitchAndUsed()
    {
        _http.Answer(HttpStatusCode.OK, """{"data":[{"id":"4","name":"Grand Theft Auto V"}],"pagination":{}}""")
             .Answer(HttpStatusCode.NoContent);

        _updater.OnAir("gta");

        await WaitForRequestsAsync(2);
        Patches.ShouldBe(["""{"title":"Heist | 24/7","game_id":"4"}"""]);
        _updater.Last.Category.ShouldBe(Gta);
    }

    [TestMethod]
    public async Task OnAir_SameYouTubeGameAgain_IsNotLookedUpTwice()
    {
        _http.Answer(HttpStatusCode.OK, """{"data":[{"id":"4","name":"Grand Theft Auto V"}],"pagination":{}}""")
             .Answer(HttpStatusCode.NoContent).Answer(HttpStatusCode.NoContent).Answer(HttpStatusCode.NoContent);

        _updater.OnAir("gta");
        await WaitForRequestsAsync(2);
        _updater.OnAir("/elden/boss.mp4");
        await WaitForRequestsAsync(3);
        _updater.OnAir("gta");

        await WaitForRequestsAsync(4);
        Patches[^1].ShouldBe("""{"title":"Heist | 24/7","game_id":"4"}""");
    }

    [TestMethod]
    public async Task OnAir_VideoThatCannotBeDescribed_IsAProblem()
    {
        _updater.OnAir("broken");

        for (var i = 0; i < 200 && _updater.Last.Problem is null; i++)
            await Task.Delay(10, TestContext.CancellationToken);
        _updater.Last.Problem.ShouldBe("Twitch: The disk went away.");
        _http.Requests.ShouldBeEmpty();
    }

    [TestMethod]
    public async Task OnAir_YouTubeGameTwitchDoesNotHave_UsesTheSourceOrFallback()
    {
        _http.Answer(HttpStatusCode.OK, """{"data":[],"pagination":{}}""").Answer(HttpStatusCode.NoContent);

        _updater.OnAir("gta");

        await WaitForRequestsAsync(2);
        Patches.ShouldBe(["""{"title":"Heist | 24/7","game_id":"1"}"""]);
    }

    [TestMethod]
    public async Task OnAir_TwitchDown_TriesThreeMoreTimesThenWarnsOnce()
    {
        for (var i = 0; i < 4; i++)
            _http.Answer(HttpStatusCode.ServiceUnavailable);

        _updater.OnAir("/elden/boss.mp4");

        await WaitForRequestsAsync(1);
        foreach (var (seconds, count) in new[] { (10, 2), (30, 3), (60, 4) })
        {
            _time.Advance(TimeSpan.FromSeconds(seconds - 1));
            await NothingMoreAsync(count - 1);
            _time.Advance(TimeSpan.FromSeconds(1));
            await WaitForRequestsAsync(count);
        }
        _time.Advance(TimeSpan.FromMinutes(10));
        await NothingMoreAsync(4);

        _log.Count(entry => entry.Severity is LogSeverity.Warning).ShouldBe(1);
        _updater.Last.Problem.ShouldNotBeNull();
    }

    [TestMethod]
    public async Task OnAir_NewVideoWhileRetrying_StopsTheRetries()
    {
        _http.Answer(HttpStatusCode.ServiceUnavailable).Answer(HttpStatusCode.NoContent);
        _updater.OnAir("/elden/boss.mp4");
        await WaitForRequestsAsync(1);

        _updater.OnAir("/other/intro.mp4");
        await WaitForRequestsAsync(2);
        _time.Advance(TimeSpan.FromMinutes(5));

        await NothingMoreAsync(2);
        Patches[1].ShouldBe("""{"title":"intro | 24/7","game_id":"1"}""");
    }

    [TestMethod]
    public async Task OnAir_Refused_IsNotTriedAgain()
    {
        _http.Answer(HttpStatusCode.BadRequest, """{"status":400,"message":"Game restricted for user's age and region."}""");

        _updater.OnAir("/elden/boss.mp4");

        await WaitForRequestsAsync(1);
        _time.Advance(TimeSpan.FromMinutes(5));
        await NothingMoreAsync(1);
        _updater.Last.Problem.ShouldNotBeNull().ShouldContain("Game restricted");
    }

    [TestMethod]
    public async Task OnAir_SignedOutThenSignedIn_CatchesUpWithoutARestart()
    {
        _store.SignIn = null;
        _updater.OnAir("/elden/boss.mp4");
        await NothingMoreAsync(0);
        _updater.Last.Problem.ShouldBe(TwitchChannelUpdater.NotSignedIn);

        _http.Answer(HttpStatusCode.NoContent);
        _store.SignIn = new TwitchSignIn("a", _time.GetUtcNow().AddHours(4), "r", "7", "dev", "Dev");
        await _auth.GetAsync(TestContext.CancellationToken); // Picks up the sign-in, as the CLI does every 30 s

        await WaitForRequestsAsync(1);
        Patches.ShouldBe(["""{"title":"boss | 24/7","game_id":"2"}"""]);
        _updater.Last.Problem.ShouldBeNull();
    }

    [TestMethod]
    public void OnAir_TwitchHangs_ReturnsAtOnce()
    {
        _http.Answer(_ => new TaskCompletionSource<HttpResponseMessage>().Task);

        var started = TimeProvider.System.GetTimestamp();
        _updater.OnAir("/elden/boss.mp4");

        TimeProvider.System.GetElapsedTime(started).ShouldBeLessThan(TimeSpan.FromMilliseconds(100));
    }

    [TestMethod]
    public async Task OnAir_OnlyTheTitleFollows_DoesNotAskForTheGame()
    {
        _http.Answer(HttpStatusCode.NoContent);
        _updater.SettingsChanged(Settings with { Categories = null });

        _updater.OnAir("gta");

        await WaitForRequestsAsync(1);
        _askedForGame.ShouldBe([false]);
    }

    [TestMethod]
    public async Task OnAir_YouTubeGamesTurnedOff_DoesNotAskForTheGame()
    {
        _http.Answer(HttpStatusCode.NoContent);
        _updater.SettingsChanged(Settings with { UseYouTubeGames = false });

        _updater.OnAir("gta");

        await WaitForRequestsAsync(1);
        _askedForGame.ShouldBe([false]);
        Patches.ShouldBe(["""{"title":"Heist | 24/7","game_id":"1"}"""]);
    }

    [TestMethod]
    public async Task OnAir_CategoryWithoutAnId_IsLookedUpByName()
    {
        _http.Answer(HttpStatusCode.OK, """{"data":[{"id":"1","name":"Always On"}],"pagination":{}}""").Answer(HttpStatusCode.NoContent);
        _updater.SettingsChanged(Settings with
        {
            Categories = new TwitchCategories(new("", "Always On"), new Dictionary<string, TwitchCategory>(), new Dictionary<string, TwitchCategory?>()),
        });

        _updater.OnAir("/other/intro.mp4");

        await WaitForRequestsAsync(2);
        Patches.ShouldBe(["""{"title":"intro | 24/7","game_id":"1"}"""]);
    }

    [TestMethod]
    public async Task OnAir_CategoryWithoutAnIdTwitchDoesNotHave_LeavesTheCategoryAlone()
    {
        _http.Answer(HttpStatusCode.OK, """{"data":[],"pagination":{}}""").Answer(HttpStatusCode.NoContent);
        _updater.SettingsChanged(Settings with
        {
            Categories = new TwitchCategories(new("", "Always On"), new Dictionary<string, TwitchCategory>(), new Dictionary<string, TwitchCategory?>()),
        });

        _updater.OnAir("/other/intro.mp4");

        await WaitForRequestsAsync(2);
        Patches.ShouldBe(["""{"title":"intro | 24/7"}"""]);
    }

    [TestMethod]
    public async Task SettingsChanged_UpdatesTheVideoOnAir()
    {
        _http.Answer(HttpStatusCode.NoContent).Answer(HttpStatusCode.NoContent);
        _updater.OnAir("/elden/boss.mp4");
        await WaitForRequestsAsync(1);

        _updater.SettingsChanged(Settings with { TitleTemplate = "{video}" });

        await WaitForRequestsAsync(2);
        Patches[1].ShouldBe("""{"title":"boss"}""");
    }
}
