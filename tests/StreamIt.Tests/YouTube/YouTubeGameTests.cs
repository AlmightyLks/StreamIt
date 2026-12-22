using System.Net;
using Shouldly;
using StreamIt.Engine.YouTube;
using StreamIt.Tests.Helpers;

namespace StreamIt.Tests.YouTube;

[TestClass]
public sealed class YouTubeGameTests
{
    // Trimmed by hand from the watch page of https://www.youtube.com/watch?v=pQDaO5pweLM
    private static string Page => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "YouTube", "watch-game.html"));

    [TestMethod]
    public void Find_PageWithAGame_ReturnsIt() =>
        YouTubeGame.Find(Page).ShouldBe("Grand Theft Auto V");

    [TestMethod]
    public void Find_PageWithoutAGame_ReturnsNull() =>
        YouTubeGame.Find(Page.Replace("\"Game\"", "\"Music\"")).ShouldBeNull();

    [TestMethod]
    public void Find_GameWithoutAName_ReturnsNull() =>
        YouTubeGame.Find("""<script>var ytInitialData = {"a":[{"title":{"content":"Game"}}]};</script>""").ShouldBeNull();

    [TestMethod]
    public async Task GetAsync_AsksForTheWatchPageInEnglish_AndReadsTheGame()
    {
        var http = new FakeHttp().Answer(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Page) }));

        (await YouTubeGame.GetAsync(http.Client(), "pQDaO5pweLM", CancellationToken.None)).ShouldBe("Grand Theft Auto V");
        http.Requests.Single().Uri.ShouldBe(new Uri("https://www.youtube.com/watch?v=pQDaO5pweLM&hl=en"));
        http.Requests.Single().Headers["Accept-Language"].ShouldBe("en");
    }

    [TestMethod]
    public async Task GetAsync_PageNotThere_IsNull() =>
        (await YouTubeGame.GetAsync(new FakeHttp().Answer(HttpStatusCode.NotFound).Client(), "gone", CancellationToken.None)).ShouldBeNull();

    [TestMethod]
    public async Task GetAsync_NoNetwork_IsNull() =>
        (await YouTubeGame.GetAsync(new FakeHttp().Answer(_ => throw new HttpRequestException("offline")).Client(), "x", CancellationToken.None))
            .ShouldBeNull();

    [TestMethod]
    public async Task Games_AsksYouTubeOncePerVideo()
    {
        var http = new FakeHttp().Answer(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Page) }));
        var games = new YouTubeGames(http.Client());

        (await games.GetAsync("pQDaO5pweLM", CancellationToken.None)).ShouldBe("Grand Theft Auto V");
        (await games.GetAsync("pQDaO5pweLM", CancellationToken.None)).ShouldBe("Grand Theft Auto V");
        http.Requests.Count.ShouldBe(1);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("<html>no data here</html>")]
    [DataRow("""<script>var ytInitialData = {"title":{"content":"Game"},"trailingLabel":{"cont""")]
    public void Find_BrokenPage_ReturnsNull(string page) =>
        YouTubeGame.Find(page).ShouldBeNull();
}
