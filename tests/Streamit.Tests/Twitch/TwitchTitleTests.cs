using Shouldly;
using Streamit.Engine.Twitch;

namespace Streamit.Tests.Twitch;

[TestClass]
public sealed class TwitchTitleTests
{
    [TestMethod]
    public void Render_Placeholders_AreFilledIn() =>
        TwitchTitle.Render("{video} from {source} | 24/7", "Boss fight", "Elden Ring").ShouldBe("Boss fight from Elden Ring | 24/7");

    [TestMethod]
    public void Render_UnknownPlaceholder_StaysAsTyped() =>
        TwitchTitle.Render("{video} {nope}", "A", null).ShouldBe("A {nope}");

    [TestMethod]
    public void Render_NoSource_LeavesItEmptyAndTidiesSpaces() =>
        TwitchTitle.Render("  {video}   {source} | live ", "A", null).ShouldBe("A | live");

    [TestMethod]
    public void Render_LongVideo_IsShortenedSoTheRestFits()
    {
        var title = TwitchTitle.Render("{video} | 24/7 reruns", new string('x', 300), null)!;

        title.Length.ShouldBe(TwitchTitle.MaxLength);
        title.ShouldEndWith("… | 24/7 reruns");
    }

    [TestMethod]
    public void Render_TemplateAloneTooLong_IsCutWithEllipsis()
    {
        var title = TwitchTitle.Render(new string('t', 200) + "{video}", "A", null)!;

        title.Length.ShouldBe(TwitchTitle.MaxLength);
        title.ShouldEndWith("…");
    }

    [TestMethod]
    public void Render_EmojiAtTheCut_IsNotSplit()
    {
        var title = TwitchTitle.Render("{video}", string.Concat(Enumerable.Repeat("😀", 100)), null)!;

        title.Length.ShouldBeLessThanOrEqualTo(TwitchTitle.MaxLength);
        title.ShouldEndWith("😀…"); // The last emoji before the ellipsis is whole
    }

    [TestMethod]
    public void Render_Empty_IsNull() =>
        TwitchTitle.Render("{source}", "", null).ShouldBeNull();
}
