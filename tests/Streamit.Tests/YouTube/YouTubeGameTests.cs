using Shouldly;
using Streamit.Engine.YouTube;

namespace Streamit.Tests.YouTube;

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
    [DataRow("")]
    [DataRow("<html>no data here</html>")]
    [DataRow("""<script>var ytInitialData = {"title":{"content":"Game"},"trailingLabel":{"cont""")]
    public void Find_BrokenPage_ReturnsNull(string page) =>
        YouTubeGame.Find(page).ShouldBeNull();
}
