using System.Diagnostics;
using Shouldly;
using StreamIt.Engine;
using StreamIt.Engine.Sources;
using StreamIt.Tests.Helpers;

namespace StreamIt.Tests;

/// <summary>
/// Checks what a viewer actually receives: every frame intact, timestamps and format consistent,
/// and the stream advancing at real-time speed. Each test streams for real with ffmpeg into a file.
/// </summary>
[TestClass]
[TestCategory("RequiresFfmpeg")]
public sealed class StreamQualityTests : IDisposable
{
    // Two short clips with different test patterns, so their frames can be told apart.
    private static readonly TempFolder Clips = new();

    // Clips like the ones that trouble YouTube: different sizes and keyframes over 2 seconds apart.
    private static readonly TempFolder MixedClips = new();

    // A still picture: the calmest content, where anything but true constant bitrate drops far below the target.
    private static readonly TempFolder StillClips = new();

    private static bool _hasFfmpeg;

    // Whatever encoder this machine has, so the hardware ones are checked where they exist.
    private static VideoEncoder _encoder = VideoEncoder.Software;

    private readonly TempFolder _folder = new();
    private string Output => _folder.PathTo("out.ts");

    public TestContext TestContext { get; set; } = null!;

    [ClassInitialize]
    public static async Task CreateClips(TestContext context)
    {
        var ct = context.CancellationToken;
        _encoder = await VideoEncoder.DetectAsync(ct);
        bool[] created = await Task.WhenAll(
            TestVideos.TryCreateAsync(Clips.PathTo("a.mp4"), 1.5, ct, pattern: "testsrc2"),
            TestVideos.TryCreateAsync(Clips.PathTo("b.mp4"), 1.5, ct, pattern: "testsrc"),
            TestVideos.TryCreateAsync(MixedClips.PathTo("a.mp4"), 2.5, ct, size: "320x240", keyframeSeconds: 4),
            TestVideos.TryCreateAsync(MixedClips.PathTo("b.mp4"), 2.5, ct, pattern: "testsrc", size: "480x272", keyframeSeconds: 4),
            TestVideos.TryCreateAsync(StillClips.PathTo("still.mp4"), 2, ct, pattern: "color"));
        _hasFfmpeg = created.All(ok => ok);
    }

    [ClassCleanup]
    public static void DeleteClips()
    {
        Clips.Dispose();
        MixedClips.Dispose();
        StillClips.Dispose();
    }

    [TestInitialize]
    public void RequireFfmpeg()
    {
        if (!_hasFfmpeg)
            Assert.Inconclusive("ffmpeg is not installed.");
    }

    public void Dispose() => _folder.Dispose();

    [TestMethod]
    public async Task Integrity_CopiedStream_HasEveryFrameUnchangedAndInOrder()
    {
        string[] a = await Media.GetFrameChecksumsAsync(Clips.PathTo("a.mp4"), TestContext.CancellationToken);
        string[] b = await Media.GetFrameChecksumsAsync(Clips.PathTo("b.mp4"), TestContext.CancellationToken);
        a.ShouldNotBe(b);

        await StreamAsync(Clips.Path, streamSeconds: 4);

        // The stream is cut off when it stops, so its last frames may be missing or broken.
        var received = (await Media.GetFrameChecksumsAsync(Output, TestContext.CancellationToken)).SkipLast(2).ToArray();
        received.Length.ShouldBeGreaterThan(a.Length + b.Length, "The stream should cover more than one pass");

        var expected = Enumerable.Repeat<string[]>([.. a, .. b], 1 + received.Length / (a.Length + b.Length)).SelectMany(x => x);
        foreach (var (frame, (got, want)) in received.Zip(expected).Index())
            got.ShouldBe(want, $"Frame {frame} was dropped, repeated or changed");
    }

    [TestMethod]
    public async Task Consistency_AudioAndVideo_StayContinuousAndTogether()
    {
        await StreamAsync(Clips.Path, streamSeconds: 4);

        var video = await Media.GetPacketTimesAsync(Output, "v", TestContext.CancellationToken);
        var audio = await Media.GetPacketTimesAsync(Output, "a", TestContext.CancellationToken);
        audio.Length.ShouldBeGreaterThan(100);

        ShouldBeContinuous(video, "Video");
        ShouldBeContinuous(audio, "Audio");
        Math.Abs(audio.Min() - video.Min()).ShouldBeLessThan(0.1, "Audio and video should start together");
        Math.Abs(audio.Max() - video.Max()).ShouldBeLessThan(0.5, "Audio and video should end together");
    }

    [TestMethod]
    public async Task Consistency_ReencodedStream_HasOneSizeAndKeyframesEvery2Seconds()
    {
        await StreamAsync(MixedClips.Path, streamSeconds: 3.5, new() { VideoBitrateKbps = 300 });

        var frames = await Media.GetFramesAsync(Output, TestContext.CancellationToken);
        (frames.Max(f => f.Time) - frames.Min(f => f.Time)).ShouldBeGreaterThan(3, "The stream should reach into the second clip");

        frames.Select(f => (f.Width, f.Height)).Distinct().ShouldHaveSingleItem("Every frame should have the same size");

        var keyframes = frames.Where(f => f.IsKeyframe).Select(f => f.Time).Order().ToArray();
        foreach (var (previous, next) in keyframes.Zip(keyframes.Skip(1)))
            (next - previous).ShouldBeLessThanOrEqualTo(2.05, $"Keyframes too far apart after {previous:F2}s; YouTube wants 2 seconds");
    }

    [TestMethod]
    public async Task Consistency_FixedResolutionAndFrameRate_AppliesToEveryVideo()
    {
        // The clips are 320x240 and 480x272 at 30 fps; a wider picture shows the black bars work too.
        await StreamAsync(MixedClips.Path, streamSeconds: 3.5, new() { VideoBitrateKbps = 300, Resolution = new(640, 360), FrameRate = 24 });

        var frames = await Media.GetFramesAsync(Output, TestContext.CancellationToken);
        (frames.Max(f => f.Time) - frames.Min(f => f.Time)).ShouldBeGreaterThan(3, "The stream should reach into the second clip");

        frames.Select(f => (f.Width, f.Height)).Distinct().ShouldHaveSingleItem().ShouldBe((640, 360));

        // Every frame sits on the 24 fps grid, and nearly every slot is filled. A slot may stay empty
        // where one file ends a few milliseconds before the next begins, and at the cut-off end.
        var times = frames.Select(f => f.Time).Order().ToArray();
        foreach (var time in times)
        {
            var slots = (time - times[0]) * 24;
            slots.ShouldBe(Math.Round(slots), tolerance: 0.05, $"Frame at {time:F3}s is off the 24 fps grid");
        }

        ((double)times.Length).ShouldBeGreaterThan((times[^1] - times[0]) * 24 * 0.95, "Almost every 24 fps slot should have a frame");
    }

    [TestMethod]
    public async Task Consistency_ReencodedStream_HoldsConstantBitrateEvenWhenStill()
    {
        const int kbps = 300;
        await StreamAsync(StillClips.Path, streamSeconds: 7, new() { VideoBitrateKbps = kbps });

        var packets = await Media.GetPacketSizesAsync(Output, TestContext.CancellationToken);
        var start = packets.Min(p => p.Time);

        // Bits per 2-second window, one keyframe each; the first and last windows may be partly cut off.
        var windows = packets
            .GroupBy(p => (int)((p.Time - start) / 2))
            .OrderBy(window => window.Key)
            .Select(window => window.Sum(p => p.Bytes) * 8 / 2.0 / 1000)
            .ToArray()[1..^1];

        TestContext.WriteLine($"kbit/s per 2-second window: {string.Join(", ", windows.Select(w => w.ToString("F0")))}");
        windows.Length.ShouldBeGreaterThanOrEqualTo(2);
        foreach (var rate in windows)
            rate.ShouldBe(kbps, tolerance: kbps * 0.1, "Each window should carry the set bitrate, padded if the picture is still");
    }

    /// <summary>
    /// Measures how fast stream time advances against the clock over several file switches.
    /// It samples the stream every poll and fits a line through the samples, so the jitter of any one
    /// sample averages out, and a slow start can't skew it. This is the one test that streams at real-time speed.
    /// </summary>
    [TestMethod]
    public async Task Speed_Stream_AdvancesAtRealTimeAcrossFileSwitches()
    {
        var samples = new List<(double Clock, double Stream)>();

        // Start sampling once the stream has settled, then sample for 3 seconds: two file switches.
        await TestStream.RunUntilAsync(NewLivestream(Clips.Path, new(), readRate: 1), async () =>
        {
            if (samples.Count == 0 && !await TestStream.HasStreamTimeAsync(Output, 1, TestContext.CancellationToken))
                return false;

            samples.Add(await SampleAsync());
            return samples[^1].Clock - samples[0].Clock >= 3;
        }, TestContext.CancellationToken);

        samples.Count.ShouldBeGreaterThan(10);
        var speed = Slope(samples);
        TestContext.WriteLine($"Measured speed: {speed:F3}x from {samples.Count} samples");
        // Not tighter: after a hiccup on a busy machine, ffmpeg catches up at 1.05x by design. Running
        // ahead at each file switch, the bug this guards against, measured 1.5x.
        speed.ShouldBeInRange(0.9, 1.1, $"Stream time should advance as fast as the clock, not {speed:F2}x");
    }

    /// <summary>
    /// Least-squares slope: how much stream time passes per second of clock time.
    /// </summary>
    private static double Slope(List<(double Clock, double Stream)> samples)
    {
        var clock = samples.Average(s => s.Clock);
        var stream = samples.Average(s => s.Stream);
        return samples.Sum(s => (s.Clock - clock) * (s.Stream - stream)) / samples.Sum(s => (s.Clock - clock) * (s.Clock - clock));
    }

    /// <summary>
    /// Stream time of the newest video packet, with the clock time it was read at.
    /// </summary>
    private async Task<(double Clock, double Stream)> SampleAsync()
    {
        var before = Stopwatch.GetTimestamp();
        var times = await Media.GetPacketTimesAsync(Output, "v", TestContext.CancellationToken);
        var after = Stopwatch.GetTimestamp();

        var clock = (before + after) / 2.0 / Stopwatch.Frequency;
        return (clock, times.Max());
    }

    /// <summary>
    /// Streams into <see cref="Output"/> until it holds this many seconds of video.
    /// </summary>
    private Task StreamAsync(string folder, double streamSeconds, LivestreamSettings? settings = null) =>
        TestStream.RunUntilAsync(
            NewLivestream(folder, settings ?? new(), TestStream.Rate),
            () => TestStream.HasStreamTimeAsync(Output, streamSeconds, TestContext.CancellationToken),
            TestContext.CancellationToken);

    /// <summary>
    /// The engine's log goes to the test output, to explain any failure.
    /// </summary>
    private Livestream NewLivestream(string folder, LivestreamSettings settings, double readRate)
    {
        settings.Encoder = _encoder;
        TestContext.WriteLine($"Encoding video with {_encoder}");

        return new()
        {
            Source = new FolderSource(folder),
            Destination = new FileDestination(Output),
            Settings = settings,
            Log = entry => TestContext.WriteLine(entry.ToString()),
            ReadRate = readRate,
        };
    }

    private static void ShouldBeContinuous(double[] timestamps, string stream)
    {
        timestamps.Length.ShouldBeGreaterThan(1, $"{stream} is missing");

        foreach (var (previous, next) in timestamps.Zip(timestamps.Skip(1)))
        {
            (next - previous).ShouldBeGreaterThan(0, $"{stream} timestamp went backwards at {previous:F3}s");
            (next - previous).ShouldBeLessThan(0.1, $"{stream} has a gap at {previous:F3}s");
        }
    }
}
