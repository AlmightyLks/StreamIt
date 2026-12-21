using Shouldly;
using Streamit.Engine;
using Streamit.Engine.Destinations;
using Streamit.Engine.Sources;

namespace Streamit.Tests;

[TestClass]
public sealed class LivestreamTests
{
    [TestMethod]
    [DataRow(false, false, null, StreamState.Stopped)]
    [DataRow(false, false, StreamState.Live, StreamState.Stopped)]
    [DataRow(true, false, null, StreamState.Connecting)]
    [DataRow(true, true, null, StreamState.Reconnecting)]
    [DataRow(true, true, StreamState.Connecting, StreamState.Reconnecting)]
    [DataRow(true, false, StreamState.Connecting, StreamState.Connecting)]
    [DataRow(true, true, StreamState.Live, StreamState.Live)]
    public void State_FollowsTheSession_AndSaysWhenItIsStartingOver(bool running, bool restarting, StreamState? session, StreamState state) =>
        Livestream.StateOf(running, restarting, session).ShouldBe(state);

    [TestMethod]
    public void NotStarted_IsStopped_AndHasNothingToSkip()
    {
        var livestream = new Livestream { Source = new Playlist(), Destination = new LocalDestination(), Settings = new() };

        livestream.State.ShouldBe(StreamState.Stopped);
        livestream.IsDownloadTooSlow.ShouldBeFalse();
        livestream.Skip().ShouldBeFalse();
    }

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
                "-force_key_frames", "expr:gte(t,n_forced*2)",
                "-x264-params", "nal-hrd=cbr:force-cfr=1",
            ]);
    }

    [TestMethod]
    public void GetVideoArguments_HardwareEncoder_UsesIt()
    {
        var livestream = CreateLivestream(2500);
        livestream.Settings.Encoder = new VideoEncoder("h264_nvenc");

        livestream.GetVideoArguments().ShouldContain("h264_nvenc");
    }

    [TestMethod]
    public void GetVideoArguments_Vaapi_UploadsFramesToTheGpu()
    {
        var livestream = CreateLivestream(2500);
        livestream.Settings.Encoder = new VideoEncoder("h264_vaapi");

        livestream.GetVideoArguments().ShouldBe([
            "-init_hw_device", "vaapi=va:/dev/dri/renderD128", "-filter_hw_device", "va",
            "-c:v", "h264_vaapi", "-rc_mode", "CBR",
            "-b:v", "2500k", "-minrate", "2500k", "-maxrate", "2500k", "-bufsize", "2500k",
            "-force_key_frames", "expr:gte(t,n_forced*2)",
            "-vf", "format=nv12,hwupload",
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
    public void GetVideoArguments_WithResolutionAndFrameRate_ScalesPadsAndSetsFrameRate()
    {
        var livestream = CreateLivestream(videoBitrateKbps: 2500);
        livestream.Settings.Resolution = new VideoSize(1280, 720);
        livestream.Settings.FrameRate = 30;

        var args = livestream.GetVideoArguments().ToList();
        var vfIndex = args.IndexOf("-vf");
        vfIndex.ShouldBeGreaterThanOrEqualTo(0);
        var filters = args[vfIndex + 1];
        filters.ShouldContain("zmq=b=tcp");
        filters.ShouldContain("scale=w=1280:h=720");
        filters.ShouldContain("fps=30");
    }

    [TestMethod]
    public void GetVideoArguments_FrameRateOnly_OnlySetsFrameRate()
    {
        var livestream = CreateLivestream(videoBitrateKbps: 2500);
        livestream.Settings.FrameRate = 60;

        livestream.GetVideoArguments().TakeLast(2).ShouldBe(["-vf", "fps=60"]);
    }

    [TestMethod]
    public void GetVideoArguments_WithResolution_UsesZmqForRuntimeChanges()
    {
        var livestream = CreateLivestream(videoBitrateKbps: 2500);
        livestream.Settings.Resolution = new VideoSize(1280, 720);

        var args = livestream.GetVideoArguments().ToList();
        var vfIndex = args.IndexOf("-vf");
        vfIndex.ShouldBeGreaterThanOrEqualTo(0);
        var filters = args[vfIndex + 1];
        filters.ShouldContain("zmq=b=tcp");
        filters.ShouldContain("scale=w=1280:h=720");
        filters.ShouldNotContain("pad=");
    }

    [TestMethod]
    public void GetVideoArguments_WithoutResolution_NoZmq()
    {
        var livestream = CreateLivestream(videoBitrateKbps: 2500);

        var args = livestream.GetVideoArguments().ToList();
        var vfIndex = args.IndexOf("-vf");
        if (vfIndex >= 0)
        {
            var filters = args[vfIndex + 1];
            filters.ShouldNotContain("zmq");
        }
    }

    [TestMethod]
    public void GetVideoArguments_NoBitrate_IgnoresResolutionAndFrameRate()
    {
        var livestream = CreateLivestream(videoBitrateKbps: null);
        livestream.Settings.Resolution = new VideoSize(1280, 720);
        livestream.Settings.FrameRate = 30;

        livestream.GetVideoArguments().ShouldBe(["-c:v", "copy"]);
    }

    [TestMethod]
    [DataRow("1920x1080", 1920, 1080)]
    [DataRow("1280X720", 1280, 720)]
    public void VideoSize_TryParse_ReadsWidthAndHeight(string text, int width, int height)
    {
        VideoSize.TryParse(text, out var size).ShouldBeTrue();
        size.ShouldBe(new VideoSize(width, height));
        size.ToString().ShouldBe($"{width}x{height}");
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("1920")]
    [DataRow("1920x1080x3")]
    [DataRow("0x1080")]
    [DataRow("-1920x1080")]
    [DataRow("1921x1080")]
    [DataRow("1920x1081")]
    [DataRow("widexhigh")]
    public void VideoSize_TryParse_RejectsInvalidSizes(string? text)
    {
        VideoSize.TryParse(text, out _).ShouldBeFalse();
    }

    [TestMethod]
    public void GetVideoArguments_ReadsSettingsWhenCalled()
    {
        var livestream = CreateLivestream(videoBitrateKbps: null);

        livestream.Settings.VideoBitrateKbps = 1000;

        livestream.GetVideoArguments().ShouldContain("1000k");
    }

    [TestMethod]
    public void RequestRestart_NotRunning_DoesNothing()
    {
        var livestream = CreateLivestream(videoBitrateKbps: 2500);

        Should.NotThrow(() => livestream.RequestRestart());
    }

    [TestMethod]
    public void SetVolume_NotRunning_DoesNothing()
    {
        var livestream = CreateLivestream(videoBitrateKbps: 2500);

        Should.NotThrow(() => livestream.SetVolume(50));
        livestream.Settings.VolumePercent.ShouldBe(50);
    }

    [TestMethod]
    public void SetResolution_NotRunning_UpdatesSettingsWithoutSending()
    {
        var livestream = CreateLivestream(videoBitrateKbps: 2500);

        Should.NotThrow(() => livestream.SetResolution(new VideoSize(1280, 720)));
        livestream.Settings.Resolution.ShouldBe(new VideoSize(1280, 720));
    }

    [TestMethod]
    [DataRow(1921, 1080)]
    [DataRow(1920, 1081)]
    [DataRow(641, 361)]
    public void SetResolution_OddDimensions_Throws(int width, int height)
    {
        var livestream = CreateLivestream(videoBitrateKbps: 2500);

        Should.Throw<ArgumentException>(() => livestream.SetResolution(new VideoSize(width, height)))
            .Message.ShouldContain("odd");
    }

    [TestMethod]
    public void SetResolution_Null_ClearsResolution()
    {
        var livestream = CreateLivestream(videoBitrateKbps: 2500);
        livestream.Settings.Resolution = new VideoSize(1280, 720);

        Should.NotThrow(() => livestream.SetResolution(null));
        livestream.Settings.Resolution.ShouldBeNull();
    }

    [TestMethod]
    public void SendZmqCommandCore_InvalidPort_SwallowsException()
    {
        var livestream = CreateLivestream(videoBitrateKbps: 2500);

        // A negative port makes NetMQ's Connect throw ArgumentOutOfRangeException;
        // the method swallows it, as it does for a sender that isn't bound yet.
        Should.NotThrow(() => livestream.SendZmqCommandCore(-1, "volume volume 0.5"));
    }

    [TestMethod]
    public void SendZmqCommandCore_UnboundPort_DoesNotThrow()
    {
        var livestream = CreateLivestream(videoBitrateKbps: 2500);

        // Nothing listens on this port; TrySendFrame times out and returns false, no exception.
        Should.NotThrow(() => livestream.SendZmqCommandCore(59999, "volume volume 0.5"));
    }

    private static Livestream CreateLivestream(int? videoBitrateKbps) => new()
    {
        Source = new FolderSource(Path.GetTempPath()),
        Destination = new LocalDestination(),
        Settings = new LivestreamSettings { VideoBitrateKbps = videoBitrateKbps },
    };
}
