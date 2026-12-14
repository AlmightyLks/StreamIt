using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using CliWrap;
using CliWrap.Buffered;
using Shouldly;
using Streamit.Engine;
using Streamit.Engine.Destinations;
using Streamit.Engine.Sources;
using Streamit.Tests.Helpers;

namespace Streamit.Tests;

/// <summary>
/// These tests stream for real with ffmpeg into a file, so they take a few seconds each.
/// </summary>
[TestClass]
[TestCategory("RequiresFfmpeg")]
public sealed class StreamingTests : IDisposable
{
    private static readonly TempFolder Clips = new();
    private static bool _hasFfmpeg;

    private readonly TempFolder _folder = new();
    private string Output => _folder.PathTo("out.ts");
    private string UnwritableOutput => Path.Combine(_folder.Path, "missing folder", "out.ts");

    public TestContext TestContext { get; set; } = null!;

    [ClassInitialize]
    public static async Task CreateClips(TestContext context)
    {
        bool[] created = await Task.WhenAll(
            TestVideos.TryCreateAsync(Clips.PathTo("a.mp4"), 1.5, context.CancellationToken),
            TestVideos.TryCreateAsync(Clips.PathTo("b.mp4"), 1.5, context.CancellationToken));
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
    public async Task StartAsync_PlaysVideosBackToBackAndLoops()
    {
        var log = await StreamAsync(new FolderSource(Clips.Path), until: _ => OutputReachesAsync(4));

        var played = log.Where(line => line.StartsWith("Playing ")).ToList();
        played.Count.ShouldBeGreaterThanOrEqualTo(3);
        played[0].ShouldContain("a.mp4");
        played[1].ShouldContain("b.mp4");
        played[2].ShouldContain("a.mp4");

        var timestamps = await GetVideoTimestampsAsync(Output);
        timestamps.Length.ShouldBeGreaterThan(100);
        ShouldBeContinuous(timestamps);
    }

    [TestMethod]
    public async Task StartAsync_WithBitrate_ReencodesVideo()
    {
        await StreamAsync(new FolderSource(Clips.Path), until: _ => OutputReachesAsync(2.5), new() { VideoBitrateKbps = 300 });

        var timestamps = await GetVideoTimestampsAsync(Output);
        timestamps.Length.ShouldBeGreaterThan(60);
        ShouldBeContinuous(timestamps);
    }

    [TestMethod]
    public async Task StartAsync_SkipsFilesThatAreNotVideos()
    {
        await File.WriteAllTextAsync(_folder.PathTo("videos/a.mp4"), "not a video", TestContext.CancellationToken);
        File.Copy(Clips.PathTo("a.mp4"), _folder.PathTo("videos/b.mp4"));

        var log = await StreamAsync(new FolderSource(_folder.PathTo("videos")), until: log => HasPlayed(log, "b.mp4"));

        log.ShouldContain(line => line.StartsWith("Skipping ") && line.Contains("a.mp4"));
        log.ShouldContain(line => line.StartsWith("Playing ") && line.Contains("b.mp4"));
    }

    [TestMethod]
    public async Task StartAsync_NoVideos_LogsAndStops()
    {
        var log = await StreamAsync(new FolderSource(_folder.Path));

        log.ShouldContain("No playable videos found.");
    }

    [TestMethod]
    public async Task StartAsync_FeederFails_LogsAndContinues()
    {
        await TestVideos.CreateSubtitleOnlyAsync(_folder.PathTo("videos/a.mp4"), TestContext.CancellationToken);
        File.Copy(Clips.PathTo("a.mp4"), _folder.PathTo("videos/b.mp4"));

        var log = await StreamAsync(new FolderSource(_folder.PathTo("videos")), until: log => HasPlayed(log, "b.mp4"));

        log.ShouldContain(line => line.StartsWith("Feeder for ") && line.Contains("a.mp4") && line.Contains("exited with code"));
        log.ShouldContain(line => line.StartsWith("Playing ") && line.Contains("b.mp4"));
    }

    [TestMethod]
    public async Task StartAsync_SenderFails_Throws()
    {
        var log = new ConcurrentQueue<string>();

        var exception = await Should.ThrowAsync<InvalidOperationException>(() =>
            RunAsync(new FolderSource(Clips.Path), output: UnwritableOutput, log: log.Enqueue));

        exception.Message.ShouldContain("exited with code");
        log.ShouldContain(line => line.StartsWith("Sender: ") && line.Contains("missing folder"));
    }

    [TestMethod]
    public async Task StartAsync_WithoutLog_HandlesEveryCase()
    {
        await File.WriteAllTextAsync(_folder.PathTo("videos/a.mp4"), "not a video", TestContext.CancellationToken);
        await TestVideos.CreateSubtitleOnlyAsync(_folder.PathTo("videos/b.mp4"), TestContext.CancellationToken);
        File.Copy(Clips.PathTo("a.mp4"), _folder.PathTo("videos/c.mp4"));
        var empty = Directory.CreateDirectory(_folder.PathTo("empty")).FullName;

        await RunAsync(new FolderSource(_folder.PathTo("videos")), until: () => OutputReachesAsync(0.5));
        await RunAsync(new FolderSource(empty));
        await Should.ThrowAsync<InvalidOperationException>(() =>
            RunAsync(new FolderSource(Clips.Path), output: UnwritableOutput));
    }

    [TestMethod]
    public async Task StartAsync_CancelledBetweenLoops_StopsBeforeNextLoop()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        var source = new CancelAfterOneLoopSource(Clips.PathTo("a.mp4"), cts);
        var livestream = new Livestream { Source = source, Destination = new FileDestination(Output), Settings = new() };

        await Should.ThrowAsync<OperationCanceledException>(() => livestream.StartAsync(cts.Token));

        source.Loops.ShouldBe(1);
    }

    [TestMethod]
    public async Task StartAsync_ToRtmpServer_DeliversVideoAndAudio()
    {
        var port = GetFreePort();
        var received = _folder.PathTo("received.flv");
        using var giveUp = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        giveUp.CancelAfter(TimeSpan.FromSeconds(30));

        // A local ffmpeg plays the RTMP server and saves what arrives.
        var server = Cli.Wrap("ffmpeg")
            .WithArguments([
                "-v", "error",                                      // Only log errors
                "-y",                                               // Overwrite the file if it exists
                "-listen", "1",                                     // Wait for one sender to connect
                "-i", $"rtmp://127.0.0.1:{port}/live/test-key",     // Address the sender streams to
                "-c", "copy",                                       // Save it unchanged
                "-flush_packets", "1",                              // Write each packet at once, so the test sees progress
                received,                                           // Output file
            ])
            .WithValidation(CommandResultValidation.None)
            .ExecuteAsync(giveUp.Token);
        await Task.Delay(500, TestContext.CancellationToken);

        await RunAsync(new FolderSource(Clips.Path),
            until: () => TestStream.HasStreamTimeAsync(received, 2, TestContext.CancellationToken),
            destination: new RtmpDestination($"rtmp://127.0.0.1:{port}/live", "test-key"));
        await server;

        var result = await Cli.Wrap("ffprobe")
            .WithArguments([
                "-v", "error",                                      // Only log errors
                "-show_entries", "stream=codec_name",               // Print each stream's codec
                "-of", "default=noprint_wrappers=1:nokey=1",        // One bare name per line
                received,                                           // File to inspect
            ])
            .ExecuteBufferedAsync(TestContext.CancellationToken);
        result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ShouldBe(["h264", "aac"], ignoreOrder: true);
        (await GetVideoTimestampsAsync(received)).Length.ShouldBeGreaterThan(60);
    }

    [TestMethod]
    public async Task StartAsync_RtmpServerUnreachable_HidesStreamKey()
    {
        var log = new ConcurrentQueue<string>();
        var destination = new RtmpDestination($"rtmp://127.0.0.1:{GetFreePort()}/live", "secret-key");

        await Should.ThrowAsync<InvalidOperationException>(() =>
            RunAsync(new FolderSource(Clips.Path), destination: destination, log: log.Enqueue));

        log.ShouldContain(line => line.StartsWith("Sender: ") && line.Contains("/live/****"));
        log.ShouldNotContain(line => line.Contains("secret-key"));
    }

    /// <summary>
    /// Streams into <see cref="Output"/> until <paramref name="until"/> holds for the log so far,
    /// or until the stream ends by itself, and returns what was logged.
    /// </summary>
    private async Task<string[]> StreamAsync(
        LivestreamSource source,
        Func<IReadOnlyCollection<string>, Task<bool>>? until = null,
        LivestreamSettings? settings = null)
    {
        var log = new ConcurrentQueue<string>();
        await RunAsync(source, until is null ? null : () => until(log), settings, log: log.Enqueue);
        return [.. log];
    }

    private Task RunAsync(
        LivestreamSource source,
        Func<Task<bool>>? until = null,
        LivestreamSettings? settings = null,
        string? output = null,
        Action<string>? log = null,
        LivestreamDestination? destination = null)
    {
        var livestream = new Livestream
        {
            Source = source,
            Destination = destination ?? new FileDestination(output ?? Output),
            Settings = settings ?? new(),
            Log = log,
            ReadRate = TestStream.Rate,
        };

        return TestStream.RunUntilAsync(livestream, until, TestContext.CancellationToken);
    }

    private Task<bool> OutputReachesAsync(double seconds) =>
        TestStream.HasStreamTimeAsync(Output, seconds, TestContext.CancellationToken);

    private static Task<bool> HasPlayed(IReadOnlyCollection<string> log, string video) =>
        Task.FromResult(log.Any(line => line.StartsWith("Playing ") && line.Contains(video)));

    private Task<double[]> GetVideoTimestampsAsync(string path) =>
        Media.GetPacketTimesAsync(path, "v", TestContext.CancellationToken);

    private static int GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static void ShouldBeContinuous(double[] timestamps)
    {
        foreach (var (previous, next) in timestamps.Zip(timestamps.Skip(1)))
        {
            (next - previous).ShouldBeGreaterThan(0, $"Timestamp went backwards at {previous:F3}s");
            (next - previous).ShouldBeLessThan(0.1, $"Gap at {previous:F3}s");
        }
    }

    /// <summary>
    /// Yields one video, then cancels the stream once that pass through the playlist is over.
    /// </summary>
    private sealed class CancelAfterOneLoopSource(string video, CancellationTokenSource cancellation) : LivestreamSource
    {
        public int Loops { get; private set; }

        public override async IAsyncEnumerable<string> GetVideosAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Loops++;
            yield return video;
            await cancellation.CancelAsync();
        }
    }
}
