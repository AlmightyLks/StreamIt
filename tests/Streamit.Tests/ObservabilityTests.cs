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

    [TestMethod]
    public void LatestProgress_ReadsWhatTheSenderReports()
    {
        var session = new Session(null);
        session.LatestProgress.ShouldBe((null, null, null));

        session.OnProgress("frame=120");
        session.OnProgress("fps=29.71");
        session.OnProgress("bitrate=3456.7kbits/s");
        session.OnProgress("drop_frames=2");
        session.OnProgress("progress=continue");

        session.LatestProgress.ShouldBe((29.71, 3456.7, 2));
    }

    [TestMethod]
    public void LatestProgress_IgnoresLinesItCannotRead()
    {
        var session = new Session(null);
        session.OnProgress("no equals sign");
        session.OnProgress("fps=not a number");
        session.OnProgress("bitrate=N/A");
        session.OnProgress("drop_frames=not a number");

        session.LatestProgress.ShouldBe((null, null, null));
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
        stats.Load.ShouldBe(SystemLoad.Read());
        MeasureHasTheMachine(stats);
    }

    [TestMethod]
    public void MeasureCpuAndRam_CountsLivingProcesses_AndSkipsGoneOnes()
    {
        var (cpuPercent, ramBytes) = Livestream.MeasureCpuAndRam([Environment.ProcessId, int.MaxValue]);

        MeasureHasTheMachine(new StreamStatistics(null, null, null, null, cpuPercent, ramBytes, null));
    }

    [TestMethod]
    public void ParseLoad_ReadsTheFirstLoadAverage()
    {
        SystemLoad.Parse("0.41 0.27 0.19 1/234 5678").ShouldBe(0.41);
        SystemLoad.Parse("not a load average").ShouldBeNull();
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
