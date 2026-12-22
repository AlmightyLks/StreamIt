using Shouldly;
using StreamIt.Engine.Destinations;

namespace StreamIt.Tests.Destinations;

[TestClass]
public sealed class RtmpDestinationTests
{
    [TestMethod]
    [DataRow("rtmp://example.com/live")]
    [DataRow("rtmp://example.com/live/")]
    public void GetOutputArguments_AppendsStreamKeyToUrl(string url)
    {
        new RtmpDestination(url, "abc-123").GetOutputArguments()
            .ShouldBe(["-f", "flv", "-flvflags", "no_duration_filesize", "rtmp://example.com/live/abc-123"]);
    }

    [TestMethod]
    public void Redact_MasksEveryStreamKey()
    {
        new RtmpDestination("rtmp://example.com/live", "abc-123")
            .Redact("rtmp://example.com/live/abc-123 failed, abc-123")
            .ShouldBe("rtmp://example.com/live/**** failed, ****");
    }

    [TestMethod]
    public void Redact_EmptyKey_LeavesTextUnchanged()
    {
        new RtmpDestination("rtmp://example.com/live", "").Redact("some text").ShouldBe("some text");
    }

    [TestMethod]
    public void ToString_LeavesOutStreamKey()
    {
        new RtmpDestination("rtmp://example.com/live", "abc-123").ToString()
            .ShouldBe("RtmpDestination { Url = rtmp://example.com/live }");
    }

    [TestMethod]
    public void YouTube_UsesEncryptedIngest()
    {
        var youTube = new YouTubeDestination("abc-123");

        youTube.GetOutputArguments().Last().ShouldBe("rtmps://a.rtmps.youtube.com:443/live2/abc-123");
        youTube.ToString().ShouldBe("YouTubeDestination { Url = rtmps://a.rtmps.youtube.com:443/live2 }");
        youTube.Redact("abc-123").ShouldBe("****");
    }

    [TestMethod]
    public void Twitch_UsesNearestIngest()
    {
        var twitch = new TwitchDestination("live_123");

        twitch.GetOutputArguments().Last().ShouldBe("rtmp://live.twitch.tv/app/live_123");
        twitch.ToString().ShouldBe("TwitchDestination { Url = rtmp://live.twitch.tv/app }");
        twitch.Redact("rtmp://live.twitch.tv/app/live_123: refused").ShouldBe("rtmp://live.twitch.tv/app/****: refused");
    }

    [TestMethod]
    public void Equality_ComparesUrlAndKey()
    {
        new YouTubeDestination("a").ShouldBe(new YouTubeDestination("a"));
        new YouTubeDestination("a").ShouldNotBe(new YouTubeDestination("b"));
        ((RtmpDestination)new TwitchDestination("a")).ShouldNotBe(new YouTubeDestination("a"));
        new RtmpDestination("rtmp://x", "a").ShouldNotBe(new RtmpDestination("rtmp://y", "a"));
    }
}
