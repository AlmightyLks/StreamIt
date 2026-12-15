using Shouldly;
using Streamit.Engine;
using Streamit.Tests.Helpers;

namespace Streamit.Tests;

/// <summary>
/// These tests run the real ffprobe, so it needs to be on the PATH.
/// </summary>
[TestClass]
[TestCategory("RequiresFfmpeg")]
public sealed class FormatTests
{
    private static readonly TempFolder Folder = new();
    private static string? _clip;
    private static string? _gapClip;
    private static string? _bigClip;
    private static string? _cbrClip;

    public TestContext TestContext { get; set; } = null!;

    [ClassInitialize]
    public static async Task CreateClips(TestContext context)
    {
        bool[] created = await Task.WhenAll(
            TestVideos.TryCreateAsync(Folder.PathTo("clip.mp4"), 2, context.CancellationToken),
            TestVideos.TryCreateAsync(Folder.PathTo("gap.mp4"), 8, context.CancellationToken, keyframeSeconds: 6),
            TestVideos.TryCreateAsync(Folder.PathTo("big.mp4"), 2, context.CancellationToken, size: "640x480"),
            TestVideos.TryCreateAsync(Folder.PathTo("cbr.mp4"), 2, context.CancellationToken, size: "1280x720", videoBitrateKbps: 7000));
        _clip = created[0] ? Folder.PathTo("clip.mp4") : null;
        _gapClip = created[1] ? Folder.PathTo("gap.mp4") : null;
        _bigClip = created[2] ? Folder.PathTo("big.mp4") : null;
        _cbrClip = created[3] ? Folder.PathTo("cbr.mp4") : null;
    }

    [ClassCleanup]
    public static void DeleteFolder() => Folder.Dispose();

    [TestInitialize]
    public void RequireFfmpeg()
    {
        if (_clip is null)
            Assert.Inconclusive("ffmpeg is not installed.");
    }

    [TestMethod]
    public async Task GetFormatAsync_Video_ReportsItsSizeWithoutProblems()
    {
        var format = await Livestream.GetFormatAsync(_clip!, null, TestContext.CancellationToken);

        var result = format.ShouldNotBeNull();
        result.Size.ShouldBe(new VideoSize(320, 240));
        result.Problems.ShouldBeEmpty();
    }

    [TestMethod]
    public async Task GetFormatAsync_SizeDiffersFromTheFirstVideo_Warns()
    {
        var format = await Livestream.GetFormatAsync(_bigClip!, new VideoSize(320, 240), TestContext.CancellationToken);

        format.ShouldNotBeNull().Problems.ShouldHaveSingleItem().ShouldContain("differs from the first video's 320x240");
    }

    [TestMethod]
    public async Task GetFormatAsync_KeyframesTooFarApart_Warns()
    {
        var format = await Livestream.GetFormatAsync(_gapClip!, null, TestContext.CancellationToken);

        format.ShouldNotBeNull().Problems.ShouldHaveSingleItem().ShouldContain("keyframes can be 6 s apart");
    }

    [TestMethod]
    public async Task GetFormatAsync_BitrateOverTwitchsCap_Warns()
    {
        var format = await Livestream.GetFormatAsync(_cbrClip!, null, TestContext.CancellationToken);

        format.ShouldNotBeNull().Problems.ShouldHaveSingleItem().ShouldContain("over Twitch's cap of 6000");
    }

    [TestMethod]
    public async Task GetFormatAsync_MissingFile_ReturnsNull() =>
        (await Livestream.GetFormatAsync(Folder.PathTo("missing.mp4"), null, TestContext.CancellationToken)).ShouldBeNull();

    [TestMethod]
    public async Task GetFormatAsync_NotAVideo_ReturnsNull()
    {
        var path = Folder.PathTo("not a video.mp4");
        await File.WriteAllTextAsync(path, "hello", TestContext.CancellationToken);

        (await Livestream.GetFormatAsync(path, null, TestContext.CancellationToken)).ShouldBeNull();
    }
}
