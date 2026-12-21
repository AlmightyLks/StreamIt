using Shouldly;
using Streamit.Engine.Twitch;

namespace Streamit.Tests.Twitch;

[TestClass]
public sealed class TwitchCategoriesTests
{
    private static readonly TwitchCategory AlwaysOn = new("1", "Always On");
    private static readonly TwitchCategory EldenRing = new("2", "Elden Ring");
    private static readonly TwitchCategory DarkSouls = new("3", "Dark Souls III");
    private static readonly TwitchCategory Gta = new("4", "Grand Theft Auto V");

    private static readonly VideoInfo Boss = new("/videos/elden/boss.mp4", "boss", "/videos/elden", "elden");

    private static TwitchCategories Categories(Dictionary<string, TwitchCategory?>? byVideo = null) =>
        new(AlwaysOn, new Dictionary<string, TwitchCategory> { ["/videos/elden"] = EldenRing }, byVideo ?? []);

    [TestMethod]
    public void For_VideoOwnCategory_Wins() =>
        Categories(new() { [Boss.Key] = DarkSouls }).For(Boss, Gta).ShouldBe(DarkSouls);

    [TestMethod]
    public void For_YouTubeGame_BeatsSource() =>
        Categories().For(Boss, Gta).ShouldBe(Gta);

    [TestMethod]
    public void For_VideoSetToFallback_IgnoresYouTubeGame() =>
        Categories(new() { [Boss.Key] = null }).For(Boss, Gta).ShouldBe(AlwaysOn);

    [TestMethod]
    public void For_NoOwn_UsesSource() =>
        Categories().For(Boss, youTubeGame: null).ShouldBe(EldenRing);

    [TestMethod]
    public void For_NeitherSet_UsesFallback() =>
        Categories().For(Boss with { SourceKey = "/videos/other" }, youTubeGame: null).ShouldBe(AlwaysOn);

    [TestMethod]
    public void For_VideoSetToFallback_SkipsSource() =>
        Categories(new() { [Boss.Key] = null }).For(Boss, youTubeGame: null).ShouldBe(AlwaysOn);

    [TestMethod]
    public void For_NoSourceKey_UsesFallback() =>
        Categories().For(Boss with { SourceKey = null }, youTubeGame: null).ShouldBe(AlwaysOn);
}
