using Shouldly;
using StreamIt.Engine;

namespace StreamIt.Tests;

[TestClass]
public sealed class VideoEncoderTests
{
    [TestMethod]
    public void GetEncodeArguments_Software_IsX264AtConstantBitrate()
    {
        VideoEncoder.Software.GetEncodeArguments(2500).ShouldBe([
            "-c:v", "libx264", "-preset", "veryfast", "-pix_fmt", "yuv420p",
            "-b:v", "2500k", "-minrate", "2500k", "-maxrate", "2500k", "-bufsize", "2500k",
            "-force_key_frames", "expr:gte(t,n_forced*2)",
            "-x264-params", "nal-hrd=cbr:force-cfr=1",
        ]);
    }

    [TestMethod]
    public void GetEncodeArguments_Nvenc_IsConstantBitrateWithIdrKeyframes()
    {
        new VideoEncoder("h264_nvenc").GetEncodeArguments(2500).ShouldBe([
            "-c:v", "h264_nvenc", "-preset", "p4", "-pix_fmt", "yuv420p",
            "-rc", "cbr", "-forced-idr", "1",
            "-b:v", "2500k", "-minrate", "2500k", "-maxrate", "2500k", "-bufsize", "2500k",
            "-force_key_frames", "expr:gte(t,n_forced*2)",
        ]);
    }

    [TestMethod]
    public void GetEncodeArguments_QuickSync_IsConstantBitrate()
    {
        new VideoEncoder("h264_qsv").GetEncodeArguments(2500).ShouldBe([
            "-c:v", "h264_qsv", "-preset", "veryfast", "-pix_fmt", "yuv420p",
            "-b:v", "2500k", "-minrate", "2500k", "-maxrate", "2500k", "-bufsize", "2500k",
            "-force_key_frames", "expr:gte(t,n_forced*2)",
        ]);
    }

    [TestMethod]
    public void GetEncodeArguments_Vaapi_IsConstantBitrate()
    {
        new VideoEncoder("h264_vaapi").GetEncodeArguments(2500).ShouldBe([
            "-c:v", "h264_vaapi", "-rc_mode", "CBR",
            "-b:v", "2500k", "-minrate", "2500k", "-maxrate", "2500k", "-bufsize", "2500k",
            "-force_key_frames", "expr:gte(t,n_forced*2)",
        ]);
    }

    [TestMethod]
    public void GetEncodeArguments_Amf_IsConstantBitrate()
    {
        new VideoEncoder("h264_amf").GetEncodeArguments(2500).ShouldBe([
            "-c:v", "h264_amf", "-usage", "transcoding", "-pix_fmt", "yuv420p", "-rc", "cbr",
            "-b:v", "2500k", "-minrate", "2500k", "-maxrate", "2500k", "-bufsize", "2500k",
            "-force_key_frames", "expr:gte(t,n_forced*2)",
        ]);
    }

    [TestMethod]
    public void GetEncodeArguments_VideoToolbox_IsConstantBitrate()
    {
        new VideoEncoder("h264_videotoolbox").GetEncodeArguments(2500).ShouldBe([
            "-c:v", "h264_videotoolbox", "-pix_fmt", "yuv420p", "-realtime", "1",
            "-b:v", "2500k", "-minrate", "2500k", "-maxrate", "2500k", "-bufsize", "2500k",
            "-force_key_frames", "expr:gte(t,n_forced*2)",
        ]);
    }

    [TestMethod]
    public void GetEncodeArguments_UnknownEncoder_Throws()
    {
        Should.Throw<NotSupportedException>(() => new VideoEncoder("h264_nope").GetEncodeArguments(2500).ToList());
    }

    [TestMethod]
    public void GetGlobalArguments_OnlyVaapiNeedsADevice()
    {
        foreach (var encoder in VideoEncoder.Hardware)
            encoder.GetGlobalArguments().ShouldBe(
                encoder.Name == "h264_vaapi" ? ["-init_hw_device", "vaapi=va:/dev/dri/renderD128", "-filter_hw_device", "va"] : [],
                customMessage: encoder.Name);
        VideoEncoder.Software.GetGlobalArguments().ShouldBe([]);
    }

    [TestMethod]
    public void GetFilterArguments_Vaapi_UploadsFramesToTheGpu()
    {
        new VideoEncoder("h264_vaapi").GetFilterArguments(new VideoSize(1280, 720), 30).ShouldBe([
            "-vf", "scale=1280:720:force_original_aspect_ratio=decrease:force_divisible_by=2,pad=1280:720:(ow-iw)/2:(oh-ih)/2,setsar=1,fps=30,format=nv12,hwupload",
        ]);
        new VideoEncoder("h264_vaapi").GetFilterArguments(null, null).ShouldBe(["-vf", "format=nv12,hwupload"]);
    }

    [TestMethod]
    public void GetFilterArguments_Software_NeedsNoUpload()
    {
        VideoEncoder.Software.GetFilterArguments(new VideoSize(1280, 720), 30).ShouldBe([
            "-vf", "scale=1280:720:force_original_aspect_ratio=decrease:force_divisible_by=2,pad=1280:720:(ow-iw)/2:(oh-ih)/2,setsar=1,fps=30",
        ]);
        VideoEncoder.Software.GetFilterArguments(null, null).ShouldBe([]);
    }

    [TestMethod]
    public async Task DetectAsync_TakesTheFirstEncoderThatWorks()
    {
        var encoder = await VideoEncoder.DetectAsync((candidate, _) =>
            Task.FromResult(candidate.Name is "h264_nvenc" or "h264_videotoolbox"), TestContext.CancellationToken);

        encoder.Name.ShouldBe("h264_nvenc");
    }

    [TestMethod]
    public async Task DetectAsync_NoneWork_FallsBackToSoftware()
    {
        var encoder = await VideoEncoder.DetectAsync((_, _) => Task.FromResult(false), TestContext.CancellationToken);

        encoder.ShouldBe(VideoEncoder.Software);
    }

    [TestMethod]
    public async Task DetectAsync_WithTheRealProbe_FindsWhateverThisMachineHas()
    {
        var encoder = await VideoEncoder.DetectAsync(TestContext.CancellationToken);

        (encoder == VideoEncoder.Software || VideoEncoder.Hardware.Contains(encoder)).ShouldBeTrue();
    }

    [TestMethod]
    public async Task WorksAsync_Software_EncodesTheTestClip()
    {
        (await VideoEncoder.WorksAsync(VideoEncoder.Software, TestContext.CancellationToken)).ShouldBeTrue();
    }

    [TestMethod]
    public async Task WorksAsync_MissingEncoderOrFfmpeg_DoesNot()
    {
        (await VideoEncoder.WorksAsync(new VideoEncoder("h264_nope"), TestContext.CancellationToken)).ShouldBeFalse();
        (await VideoEncoder.WorksAsync(VideoEncoder.Software, TestContext.CancellationToken, "no-such-ffmpeg-here")).ShouldBeFalse();
    }

    [TestMethod]
    [DataRow("libx264", "the CPU (x264)")]
    [DataRow("h264_nvenc", "NVIDIA NVENC")]
    [DataRow("h264_qsv", "Intel Quick Sync")]
    [DataRow("h264_vaapi", "VAAPI")]
    [DataRow("h264_amf", "AMD AMF")]
    [DataRow("h264_videotoolbox", "VideoToolbox")]
    [DataRow("h264_nope", "h264_nope")]
    public void ToString_SaysWhatItIsInWords(string name, string expected)
    {
        new VideoEncoder(name).ToString().ShouldBe(expected);
    }

    public TestContext TestContext { get; set; } = null!;
}
