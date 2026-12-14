using Shouldly;
using Streamit.Engine;
using Streamit.Engine.Destinations;
using Streamit.Engine.Sources;

namespace Streamit.Tests;

[TestClass]
public sealed class LivestreamTests
{
    [TestMethod]
    public void GetVideoArguments_NoBitrate_CopiesVideo()
    {
        CreateLivestream(videoBitrateKbps: null).GetVideoArguments()
            .ShouldBe(["-c:v", "copy"]);
    }

    [TestMethod]
    public void GetVideoArguments_WithBitrate_ReencodesAtConstantBitrate()
    {
        CreateLivestream(videoBitrateKbps: 2500).GetVideoArguments()
            .ShouldBe([
                "-c:v", "libx264", "-preset", "veryfast", "-pix_fmt", "yuv420p",
                "-b:v", "2500k", "-minrate", "2500k", "-maxrate", "2500k", "-bufsize", "2500k",
                "-x264-params", "nal-hrd=cbr:force-cfr=1",
                "-force_key_frames", "expr:gte(t,n_forced*2)",
            ]);
    }

    [TestMethod]
    [DataRow(1, "1k")]
    [DataRow(6000, "6000k")]
    public void GetVideoArguments_BufferIsOneSecond(int kbps, string expectedBuffer)
    {
        var arguments = CreateLivestream(kbps).GetVideoArguments().ToList();

        arguments[arguments.IndexOf("-bufsize") + 1].ShouldBe(expectedBuffer);
    }

    [TestMethod]
    public void GetVideoArguments_ReadsSettingsWhenCalled()
    {
        var livestream = CreateLivestream(videoBitrateKbps: null);

        livestream.Settings.VideoBitrateKbps = 1000;

        livestream.GetVideoArguments().ShouldContain("1000k");
    }

    private static Livestream CreateLivestream(int? videoBitrateKbps) => new()
    {
        Source = new FolderSource(Path.GetTempPath()),
        Destination = new LocalDestination(),
        Settings = new LivestreamSettings { VideoBitrateKbps = videoBitrateKbps },
    };
}
