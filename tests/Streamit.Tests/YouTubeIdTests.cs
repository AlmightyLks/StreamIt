using Shouldly;
using Streamit.Desktop.ViewModels;

namespace Streamit.Tests;

[TestClass]
public sealed class YouTubeIdTests
{
    [TestMethod]
    public void YouTubeIdOf_WatchUrl_ExtractsId()
    {
        SetupViewModel.YouTubeIdOf("https://www.youtube.com/watch?v=x64_qHDUbew")
            .ShouldBe("x64_qHDUbew");
    }

    [TestMethod]
    public void YouTubeIdOf_WatchUrlWithExtraParams_ExtractsId()
    {
        SetupViewModel.YouTubeIdOf("https://www.youtube.com/watch?v=abc123&t=42s")
            .ShouldBe("abc123");
    }

    [TestMethod]
    public void YouTubeIdOf_YoutuDotBe_ExtractsId()
    {
        SetupViewModel.YouTubeIdOf("https://youtu.be/x64_qHDUbew")
            .ShouldBe("x64_qHDUbew");
    }

    [TestMethod]
    public void YouTubeIdOf_YoutuDotBeWithParams_ExtractsId()
    {
        SetupViewModel.YouTubeIdOf("https://youtu.be/abc123?t=42")
            .ShouldBe("abc123");
    }

    [TestMethod]
    public void YouTubeIdOf_LocalFilePath_ReturnsNull()
    {
        SetupViewModel.YouTubeIdOf("/home/user/videos/index.mp4").ShouldBeNull();
    }

    [TestMethod]
    public void YouTubeIdOf_RelativePath_ReturnsNull()
    {
        SetupViewModel.YouTubeIdOf("videos/index.mp4").ShouldBeNull();
    }

    [TestMethod]
    public void YouTubeIdOf_ChannelUrl_ReturnsNull()
    {
        SetupViewModel.YouTubeIdOf("https://www.youtube.com/@DarkViperAU").ShouldBeNull();
    }

    [TestMethod]
    public void YouTubeIdOf_PlaylistUrl_ReturnsNull()
    {
        SetupViewModel.YouTubeIdOf("https://www.youtube.com/playlist?list=PLabc123").ShouldBeNull();
    }

    [TestMethod]
    public void YouTubeIdOf_NotAUri_ReturnsNull()
    {
        SetupViewModel.YouTubeIdOf("not a uri at all").ShouldBeNull();
    }

    [TestMethod]
    public void YouTubeIdOf_EmptyString_ReturnsNull()
    {
        SetupViewModel.YouTubeIdOf("").ShouldBeNull();
    }

    [TestMethod]
    public void YouTubeIdOf_HttpWatchUrl_ExtractsId()
    {
        SetupViewModel.YouTubeIdOf("http://www.youtube.com/watch?v=abc123")
            .ShouldBe("abc123");
    }

    [TestMethod]
    public void YouTubeIdOf_MobileWatchUrl_ExtractsId()
    {
        SetupViewModel.YouTubeIdOf("https://m.youtube.com/watch?v=abc123")
            .ShouldBe("abc123");
    }
}
