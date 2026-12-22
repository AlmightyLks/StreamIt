using Shouldly;
using Streamit.Engine;
using Streamit.Engine.Sources;
using Streamit.Tests.Helpers;

namespace Streamit.Tests;

/// <summary>
/// These tests run the real ffmpeg, so it needs to be on the PATH.
/// </summary>
[TestClass]
[TestCategory("RequiresFfmpeg")]
public sealed class ConvertTests
{
    private static readonly TempFolder Clips = new();
    private static bool _hasFfmpeg;

    private readonly TempFolder _folder = new();

    /// <summary>A small profile, so the conversions stay quick.</summary>
    private static ConversionProfile Profile { get; } = new(new VideoSize(320, 240), 30, 300);

    public TestContext TestContext { get; set; } = null!;

    [ClassInitialize]
    public static async Task CreateClips(TestContext context)
    {
        bool[] created = await Task.WhenAll(
            TestVideos.TryCreateAsync(Clips.PathTo("a.mp4"), 1.5, context.CancellationToken),
            TestVideos.TryCreateAsync(Clips.PathTo("b.mkv"), 1.5, context.CancellationToken));
        _hasFfmpeg = created.All(ok => ok);
    }

    [ClassCleanup]
    public static void DeleteClips() => Clips.Dispose();

    [TestInitialize]
    public void RequireFfmpeg()
    {
        if (!_hasFfmpeg)
            Assert.Inconclusive("ffmpeg is not installed.");
    }

    public void Dispose() => _folder.Dispose();

    [TestMethod]
    public async Task ConvertAsync_Video_WritesTheProfilesFormat()
    {
        var output = _folder.PathTo("out.mp4");

        await VideoConvert.ConvertAsync(Clips.PathTo("a.mp4"), output, Profile, TestContext.CancellationToken);

        var codecs = await Media.GetStreamValuesAsync(output, "codec_name", TestContext.CancellationToken);
        codecs.ShouldBe(["h264", "aac"], ignoreOrder: true);
        var (width, height) = await Media.GetSizeAsync(output, TestContext.CancellationToken);
        width.ShouldBe(320);
        height.ShouldBe(240);
        var fps = await Media.GetStreamValuesAsync(output, "r_frame_rate", TestContext.CancellationToken, "v:0");
        fps.ShouldBe(["30/1"]);
    }

    [TestMethod]
    public async Task ConvertAsync_DifferentSize_ScalesWithBlackBars()
    {
        var output = _folder.PathTo("out.mp4");

        await VideoConvert.ConvertAsync(Clips.PathTo("a.mp4"), output, new(new VideoSize(640, 480), 30, 300), TestContext.CancellationToken);

        var (width, height) = await Media.GetSizeAsync(output, TestContext.CancellationToken);
        width.ShouldBe(640);
        height.ShouldBe(480);
    }

    [TestMethod]
    public async Task ConvertAsync_OutputExists_LeavesItAsTheCache()
    {
        var output = _folder.PathTo("out.mp4");
        await File.WriteAllTextAsync(output, "cached", TestContext.CancellationToken);

        await VideoConvert.ConvertAsync(Clips.PathTo("a.mp4"), output, Profile, TestContext.CancellationToken);

        (await File.ReadAllTextAsync(output, TestContext.CancellationToken)).ShouldBe("cached");
    }

    [TestMethod]
    public async Task ConvertAsync_NotAVideo_ThrowsAndLeavesNothingBehind()
    {
        var input = _folder.PathTo("not a video.mp4");
        await File.WriteAllTextAsync(input, "hello", TestContext.CancellationToken);
        var output = _folder.PathTo("out.mp4");

        await Should.ThrowAsync<InvalidOperationException>(() =>
            VideoConvert.ConvertAsync(input, output, Profile, TestContext.CancellationToken));

        File.Exists(output).ShouldBeFalse();
        File.Exists(output + ".part").ShouldBeFalse();
    }

    [TestMethod]
    public async Task ConvertAsync_FailedConversionWithExistingPartial_DeletesThePartial()
    {
        // A partial file from an earlier interrupted run must be cleaned up when this run fails too.
        var input = _folder.PathTo("not a video.mp4");
        await File.WriteAllTextAsync(input, "hello", TestContext.CancellationToken);
        var output = _folder.PathTo("out.mp4");
        var partial = output + ".part";
        await File.WriteAllTextAsync(partial, "leftover", TestContext.CancellationToken);

        await Should.ThrowAsync<InvalidOperationException>(() =>
            VideoConvert.ConvertAsync(input, output, Profile, TestContext.CancellationToken));

        File.Exists(partial).ShouldBeFalse();
        File.Exists(output).ShouldBeFalse();
    }

    [TestMethod]
    public async Task PrepareAsync_Folder_ConvertsEveryVideoKeepingTheStructure()
    {
        Directory.CreateDirectory(_folder.PathTo("videos/sub"));
        File.Copy(Clips.PathTo("a.mp4"), _folder.PathTo("videos/a.mp4"));
        File.Copy(Clips.PathTo("b.mkv"), _folder.PathTo("videos/sub/b.mkv"));

        var converted = await VideoConvert.PrepareAsync(new FolderSource(_folder.PathTo("videos")), _folder.PathTo("out"), Profile,
            ct: TestContext.CancellationToken);

        converted.Converted.ShouldBe(2);
        (await Media.GetStreamValuesAsync(_folder.PathTo("out/a.mp4"), "codec_name", TestContext.CancellationToken))
            .ShouldBe(["h264", "aac"], ignoreOrder: true);
        (await Media.GetStreamValuesAsync(_folder.PathTo("out/sub/b.mp4"), "codec_name", TestContext.CancellationToken))
            .ShouldBe(["h264", "aac"], ignoreOrder: true);
    }

    [TestMethod]
    public async Task PrepareAsync_AlreadyConverted_SkipsThem()
    {
        Directory.CreateDirectory(_folder.PathTo("videos"));
        File.Copy(Clips.PathTo("a.mp4"), _folder.PathTo("videos/a.mp4"));
        await VideoConvert.PrepareAsync(new FolderSource(_folder.PathTo("videos")), _folder.PathTo("out"), Profile, ct: TestContext.CancellationToken);

        var converted = await VideoConvert.PrepareAsync(new FolderSource(_folder.PathTo("videos")), _folder.PathTo("out"), Profile,
            ct: TestContext.CancellationToken);

        converted.Converted.ShouldBe(0);
    }

    [TestMethod]
    public async Task PrepareAsync_UnconvertibleVideo_WarnsAndConvertsTheRest()
    {
        Directory.CreateDirectory(_folder.PathTo("videos"));
        await File.WriteAllTextAsync(_folder.PathTo("videos/bad.mp4"), "not a video", TestContext.CancellationToken);
        File.Copy(Clips.PathTo("a.mp4"), _folder.PathTo("videos/good.mp4"));
        var log = new List<LogEntry>();

        var converted = await VideoConvert.PrepareAsync(new FolderSource(_folder.PathTo("videos")), _folder.PathTo("out"), Profile,
            log.Add, TestContext.CancellationToken);

        converted.Converted.ShouldBe(1);
        log.ShouldContain(entry => entry.Severity == LogSeverity.Warning && entry.ToString().Contains("bad.mp4"));
        File.Exists(_folder.PathTo("out/good.mp4")).ShouldBeTrue();
        File.Exists(_folder.PathTo("out/bad.mp4")).ShouldBeFalse();
    }

    [TestMethod]
    public async Task PrepareAsync_WithoutLog_HandlesEveryCase()
    {
        Directory.CreateDirectory(_folder.PathTo("videos"));
        await File.WriteAllTextAsync(_folder.PathTo("videos/bad.mp4"), "not a video", TestContext.CancellationToken);
        File.Copy(Clips.PathTo("a.mp4"), _folder.PathTo("videos/good.mp4"));

        (await VideoConvert.PrepareAsync(new FolderSource(_folder.PathTo("videos")), _folder.PathTo("out"), Profile, ct: TestContext.CancellationToken)).Converted.ShouldBe(1);
        (await VideoConvert.PrepareAsync(new FolderSource(_folder.PathTo("videos")), _folder.PathTo("out"), Profile, ct: TestContext.CancellationToken)).Converted.ShouldBe(0);
    }

    [TestMethod]
    public async Task PrepareAsync_ExcludedVideo_IsNotConverted_AndItsOldCopyIsExcluded()
    {
        Directory.CreateDirectory(_folder.PathTo("videos"));
        File.Copy(Clips.PathTo("a.mp4"), _folder.PathTo("videos/a.mp4"));
        File.Copy(Clips.PathTo("a.mp4"), _folder.PathTo("videos/skip.mp4"));
        Directory.CreateDirectory(_folder.PathTo("out"));
        File.Copy(Clips.PathTo("a.mp4"), _folder.PathTo("out/skip.mp4")); // Converted by an earlier run
        var source = new FolderSource(_folder.PathTo("videos"));
        source.Exclude(_folder.PathTo("videos/skip.mp4"));

        var result = await VideoConvert.PrepareAsync(source, _folder.PathTo("out"), Profile, ct: TestContext.CancellationToken);

        result.Converted.ShouldBe(1);
        result.Source.Path.ShouldBe(_folder.PathTo("out"));
        result.Source.Excluded.ShouldBe([_folder.PathTo("out/skip.mp4")]);
        (await result.Source.GetNextVideoAsync(_folder.PathTo("out/a.mp4"), TestContext.CancellationToken)).ShouldBeNull();
    }
}
