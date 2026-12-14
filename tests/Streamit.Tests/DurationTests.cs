using Shouldly;
using Streamit.Engine;
using Streamit.Tests.Helpers;

namespace Streamit.Tests;

/// <summary>
/// These tests run the real ffprobe and ffmpeg, so they need both on the PATH.
/// </summary>
[TestClass]
[TestCategory("RequiresFfmpeg")]
public sealed class DurationTests
{
    private static readonly TempFolder Folder = new();
    private static string? _twoSecondClip;

    public TestContext TestContext { get; set; } = null!;

    [ClassInitialize]
    public static async Task CreateClip(TestContext context)
    {
        var clip = Folder.PathTo("two seconds.mp4");

        if (await TestVideos.TryCreateAsync(clip, 2, context.CancellationToken))
            _twoSecondClip = clip;
    }

    [ClassCleanup]
    public static void DeleteFolder() => Folder.Dispose();

    [TestInitialize]
    public void RequireFfmpeg()
    {
        if (_twoSecondClip is null)
            Assert.Inconclusive("ffmpeg is not installed.");
    }

    [TestMethod]
    public async Task GetDurationAsync_Video_ReturnsItsLength()
    {
        var duration = await Livestream.GetDurationAsync(_twoSecondClip!, TestContext.CancellationToken);

        duration.ShouldNotBeNull().TotalSeconds.ShouldBe(2, tolerance: 0.1);
    }

    [TestMethod]
    public async Task GetTimelineAsync_Video_CoversEveryPacketOfEachStream()
    {
        var timeline = await Livestream.GetTimelineAsync(_twoSecondClip!, TestContext.CancellationToken);

        var streams = timeline.ShouldNotBeNull().Streams;
        streams.Keys.ShouldBe(["video", "audio"], ignoreOrder: true);

        // B-frames make video decoding start before zero.
        streams["video"].Start.TotalSeconds.ShouldBeLessThan(0);
        streams["video"].End.TotalSeconds.ShouldBe(2, tolerance: 0.1);
        streams["audio"].End.TotalSeconds.ShouldBe(2, tolerance: 0.1);
    }

    [TestMethod]
    public async Task GetTimelineAsync_ReadingOnlyStartAndEnd_MatchesReadingAll()
    {
        var whole = await Livestream.GetTimelineAsync(_twoSecondClip!, TestContext.CancellationToken);
        var startAndEnd = await Livestream.GetTimelineAsync(_twoSecondClip!, TestContext.CancellationToken, readWholeUpTo: 0);

        startAndEnd.ShouldNotBeNull().Streams.OrderBy(s => s.Key)
            .ShouldBe(whole.ShouldNotBeNull().Streams.OrderBy(s => s.Key));
    }

    [TestMethod]
    public async Task GetTimelineAsync_MissingFile_ReturnsNull() =>
        (await Livestream.GetTimelineAsync(Folder.PathTo("missing.mp4"), TestContext.CancellationToken)).ShouldBeNull();

    [TestMethod]
    public async Task GetDurationAsync_MissingFile_ReturnsNull() =>
        (await Livestream.GetDurationAsync(Folder.PathTo("missing.mp4"), TestContext.CancellationToken)).ShouldBeNull();

    [TestMethod]
    public async Task GetDurationAsync_NotAVideo_ReturnsNull()
    {
        var path = Folder.PathTo("not a video.mp4");
        await File.WriteAllTextAsync(path, "hello", TestContext.CancellationToken);

        (await Livestream.GetDurationAsync(path, TestContext.CancellationToken)).ShouldBeNull();
    }
}
