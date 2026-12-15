using Shouldly;
using Streamit.Engine.Sources;

namespace Streamit.Tests.Sources;

[TestClass]
public sealed class PlaylistTests
{
    [TestMethod]
    public void Add_PutsVideosAtTheEnd_InPlayOrder()
    {
        var playlist = new Playlist();
        playlist.Add("b.mp4");
        playlist.Add("a.mp4");

        playlist.Count.ShouldBe(2);
        playlist.Videos.ShouldBe(["b.mp4", "a.mp4"]);
    }

    [TestMethod]
    public async Task GetNextVideoAsync_WalksTheQueue_AndRestartsAtTheTop()
    {
        var playlist = new Playlist();
        playlist.Add("a.mp4");
        playlist.Add("b.mp4");

        (await playlist.GetNextVideoAsync()).ShouldBe("a.mp4");
        (await playlist.GetNextVideoAsync("a.mp4")).ShouldBe("b.mp4");
        (await playlist.GetNextVideoAsync("b.mp4")).ShouldBeNull();
        (await playlist.GetNextVideoAsync()).ShouldBe("a.mp4");
    }

    [TestMethod]
    public async Task GetNextVideoAsync_EmptyQueue_HasNothing()
    {
        (await new Playlist().GetNextVideoAsync()).ShouldBeNull();
    }

    [TestMethod]
    public async Task GetNextVideoAsync_VideoGoneFromTheQueue_StartsFromTheTop()
    {
        var playlist = new Playlist();
        playlist.Add("a.mp4");
        playlist.Add("b.mp4");

        (await playlist.GetNextVideoAsync("gone.mp4")).ShouldBe("a.mp4");
    }

    [TestMethod]
    public void Remove_TakesOneCopyOut_AndSaysWhetherItWasThere()
    {
        var playlist = new Playlist();
        playlist.Add("a.mp4");
        playlist.Add("a.mp4");

        playlist.Remove("a.mp4").ShouldBeTrue();
        playlist.Videos.ShouldBe(["a.mp4"]);
        playlist.Remove("a.mp4").ShouldBeTrue();
        playlist.Videos.ShouldBe([]);
        playlist.Remove("a.mp4").ShouldBeFalse();
    }

    [TestMethod]
    public void Move_PutsAVideoAtAPosition_MovingTheOthersAlong()
    {
        var playlist = new Playlist();
        foreach (var video in new[] { "a.mp4", "b.mp4", "c.mp4" })
            playlist.Add(video);

        playlist.Move("c.mp4", 0);
        playlist.Videos.ShouldBe(["c.mp4", "a.mp4", "b.mp4"]);

        playlist.Move("c.mp4", 2);
        playlist.Videos.ShouldBe(["a.mp4", "b.mp4", "c.mp4"]);

        playlist.Move("b.mp4", 99); // Past the end: the last place
        playlist.Videos.ShouldBe(["a.mp4", "c.mp4", "b.mp4"]);
    }

    [TestMethod]
    public void Move_VideoNotInQueue_Throws()
    {
        var playlist = new Playlist();
        playlist.Add("a.mp4");

        Should.Throw<ArgumentException>(() => playlist.Move("gone.mp4", 0)).Message.ShouldContain("gone.mp4");
    }

    [TestMethod]
    public void Shuffle_KeepsEveryVideo()
    {
        var playlist = new Playlist();
        foreach (var video in new[] { "a.mp4", "b.mp4", "c.mp4", "d.mp4" })
            playlist.Add(video);

        playlist.Shuffle();

        playlist.Videos.Order().ShouldBe(["a.mp4", "b.mp4", "c.mp4", "d.mp4"]);
    }

    [TestMethod]
    public async Task ChangesWhileLive_ShowFromTheNextVideoOn()
    {
        var playlist = new Playlist();
        playlist.Add("a.mp4");
        playlist.Add("b.mp4");

        (await playlist.GetNextVideoAsync()).ShouldBe("a.mp4");

        playlist.Remove("b.mp4");
        playlist.Add("c.mp4");
        playlist.Move("c.mp4", 0);

        // The queue is now c, a: a is on air and last, so the pass ends with it and the next starts with c.
        (await playlist.GetNextVideoAsync("a.mp4")).ShouldBeNull();
        (await playlist.GetNextVideoAsync()).ShouldBe("c.mp4");
    }

    [TestMethod]
    public async Task GetNextVideoAsync_SkipsExcludedVideos()
    {
        var playlist = new Playlist();
        playlist.Add("a.mp4");
        playlist.Add("b.mp4");
        playlist.Add("c.mp4");

        playlist.Exclude("b.mp4");

        (await playlist.GetNextVideoAsync("a.mp4")).ShouldBe("c.mp4");
        playlist.Videos.ShouldBe(["a.mp4", "b.mp4", "c.mp4"], "Excluding keeps the video queued");
    }
}
