using Shouldly;
using Streamit.Engine;
using Streamit.Engine.Destinations;
using Streamit.Engine.Sources;
using Streamit.Tests.Helpers;

namespace Streamit.Tests;

[TestClass]
public sealed class ObservabilityTests : IDisposable
{
    private static readonly TempFolder Clips = new();
    private static bool _hasFfmpeg;

    private readonly TempFolder _folder = new();
    private string Output => _folder.PathTo("out.ts");

    public TestContext TestContext { get; set; } = null!;

    [ClassInitialize]
    public static async Task CreateClips(TestContext context)
    {
        _hasFfmpeg = await TestVideos.TryCreateAsync(Clips.PathTo("a.mp4"), 1.5, context.CancellationToken);
    }

    [ClassCleanup]
    public static void DeleteClips() => Clips.Dispose();

    public void Dispose() => _folder.Dispose();

    /// <summary>A clock tests move by hand.</summary>
    private sealed class ManualTime : TimeProvider
    {
        private long _now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _now;
        public void Pass(double seconds) => _now += TimeSpan.FromSeconds(seconds).Ticks;
    }

    private readonly ManualTime _time = new();
    private double _streamTime;
    private double _bytes;
    private double _frames;

    /// <summary>Reports every 0.25 s, the stream moving at this speed with 1000 kbit and 30 frames in each second of it.</summary>
    private void Send(Session session, double seconds, double speed = 1)
    {
        for (var sent = 0.0; sent < seconds; sent += 0.25)
        {
            _time.Pass(0.25);
            _streamTime += 0.25 * speed;
            _bytes += 125_000 * 0.25 * speed;
            _frames += 30 * 0.25 * speed;
            session.OnProgress($"frame={_frames:0}");
            session.OnProgress($"total_size={_bytes:0}");
            session.OnProgress($"out_time_us={_streamTime * 1e6:0}");
            session.OnProgress("drop_frames=2");
            session.OnProgress("progress=continue");
        }
    }

    [TestMethod]
    public void LatestProgress_FollowsWhatGoesOutNow()
    {
        var session = new Session(null, time: _time);
        session.LatestProgress.ShouldBe((null, null, null));

        Send(session, seconds: 60);
        session.LatestProgress.BitrateKbps!.Value.ShouldBe(1000, 10);
        session.LatestProgress.FrameRate!.Value.ShouldBe(30, 1);
        session.LatestProgress.DroppedFrames.ShouldBe(2);

        // Half as much from here on shows within seconds, however long the stream ran before.
        Send(session, seconds: 4, speed: 0.5);
        session.LatestProgress.BitrateKbps!.Value.ShouldBe(500, 10);

        // ffmpeg reports nothing while it sends nothing.
        _time.Pass(4);
        session.LatestProgress.BitrateKbps.ShouldBe(0);
    }

    [TestMethod]
    public void LatestProgress_IgnoresLinesItCannotRead()
    {
        var session = new Session(null);
        session.OnProgress("no equals sign");
        session.OnProgress("frame=not a number");
        session.OnProgress("total_size=N/A");
        session.OnProgress("drop_frames=not a number");
        session.OnProgress("progress=continue");

        session.LatestProgress.ShouldBe((null, null, null));
    }

    [TestMethod]
    public void State_TellsASlowDownloadFromSlowSending()
    {
        var session = new Session(null, time: _time);
        session.State.ShouldBe(StreamState.Connecting);

        session.Played("a.mp4", TimeSpan.Zero, TimeSpan.Zero);
        Send(session, seconds: 10);
        session.State.ShouldBe(StreamState.Live);
        session.IsStarved.ShouldBeFalse();

        // Falls behind with the sender ready for more: the video arrives too slowly.
        Send(session, seconds: 6, speed: 0.5);
        session.State.ShouldBe(StreamState.Live);
        session.IsStarved.ShouldBeTrue();
        _time.Pass(5);
        session.State.ShouldBe(StreamState.WaitingForVideo);

        Send(session, seconds: 10);
        session.IsStarved.ShouldBeFalse();

        // Falls behind while the feeder waits for the sender: the sending is slow, not the video.
        session.Waiting();
        Send(session, seconds: 6, speed: 0.5);
        session.IsStarved.ShouldBeFalse();
        _time.Pass(5);
        session.State.ShouldBe(StreamState.Halted);
    }

    [TestMethod]
    public void GetStatistics_NothingSentYet_ReportsTheMachineOnly()
    {
        var stats = new Livestream
        {
            Source = new FolderSource(Path.GetTempPath()),
            Destination = new LocalDestination(),
            Settings = new(),
        }.GetStatistics();

        stats.BitrateKbps.ShouldBeNull();
        stats.FrameRate.ShouldBeNull();
        stats.DroppedFrames.ShouldBeNull();
        stats.Resolution.ShouldBeNull();
        MeasureHasTheMachine(stats);
    }

    [TestMethod]
    public void MeasureCpuAndRam_CountsLivingProcesses_AndSkipsGoneOnes()
    {
        var (cpuPercent, ramBytes) = Livestream.MeasureCpuAndRam([Environment.ProcessId, int.MaxValue], []);

        MeasureHasTheMachine(new StreamStatistics(null, null, null, null, cpuPercent, ramBytes));
    }

    [TestMethod]
    public void MeasureCpuAndRam_DropsProcessesThatAreNoLongerAskedAbout()
    {
        var last = new Dictionary<int, (TimeSpan Used, long At)>();

        // First call tracks the current process.
        Livestream.MeasureCpuAndRam([Environment.ProcessId], last);
        last.ContainsKey(Environment.ProcessId).ShouldBeTrue();

        // Second call asks about a different (nonexistent) process; the first is dropped.
        Livestream.MeasureCpuAndRam([int.MaxValue], last);
        last.ShouldBeEmpty();
    }

    [TestMethod]
    public async Task GetStatistics_WhileStreaming_ReportsWhatIsGoingOut()
    {
        var livestream = new Livestream
        {
            Source = new FolderSource(Clips.Path),
            Destination = new FileDestination(Output),
            Settings = new() { VideoBitrateKbps = 300 },
            ReadRate = TestStream.Rate,
        };

        // The sender reports its progress twice a second, so keep reading until it has.
        StreamStatistics? stats = null;
        await TestStream.RunUntilAsync(livestream, async () =>
        {
            if (!await TestStream.HasStreamTimeAsync(Output, 1, TestContext.CancellationToken))
                return false;

            stats = livestream.GetStatistics();
            // The very first progress report carries fps=0.00; wait for a real one.
            return stats.BitrateKbps is not null && stats.FrameRate > 0;
        }, TestContext.CancellationToken);

        stats.ShouldNotBeNull();
        stats.BitrateKbps.ShouldNotBeNull().ShouldBeGreaterThan(0);
        stats.FrameRate.ShouldNotBeNull().ShouldBeGreaterThan(0);
        stats.DroppedFrames.ShouldNotBeNull().ShouldBeGreaterThanOrEqualTo(0);
        stats.Resolution.ShouldNotBeNull().ShouldBe(new VideoSize(320, 240));
        MeasureHasTheMachine(stats);
    }

    private static void MeasureHasTheMachine(StreamStatistics stats)
    {
        stats.CpuPercent.ShouldNotBeNull().ShouldBeGreaterThanOrEqualTo(0);
        stats.RamBytes.ShouldNotBeNull().ShouldBeGreaterThan(0);
    }
}
