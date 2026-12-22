using Shouldly;
using StreamIt.Engine;

namespace StreamIt.Tests;

[TestClass]
public sealed class SessionTests
{
    private static readonly ResumePoint Start = new("start.mp4", TimeSpan.FromSeconds(7));

    [TestMethod]
    public void GetResumePoint_NothingSent_StaysWhereTheSessionStarted()
    {
        var session = new Session(Start);
        session.Played("a.mp4", TimeSpan.Zero, TimeSpan.Zero);
        session.OnProgress("out_time_us=N/A");
        session.OnProgress("frame=12");

        session.GetResumePoint().ShouldBe(Start);
    }

    [TestMethod]
    public void GetResumePoint_BeforeAnyVideoWasPlaced_StaysWhereTheSessionStarted()
    {
        var session = new Session(Start);
        session.OnProgress("out_time_us=500000");

        session.GetResumePoint().ShouldBe(Start);
    }

    [TestMethod]
    public void GetResumePoint_PicksTheVideoOnAirAndHowFarIntoIt()
    {
        var session = new Session(start: null);
        session.Played("a.mp4", TimeSpan.Zero, seek: TimeSpan.FromSeconds(10));
        session.Played("b.mp4", TimeSpan.FromSeconds(5), TimeSpan.Zero);
        session.Played("c.mp4", TimeSpan.FromSeconds(9), TimeSpan.Zero); // Already fed, not yet on air

        session.OnProgress("out_time_us=3000000");
        session.GetResumePoint().ShouldBe(new ResumePoint("a.mp4", TimeSpan.FromSeconds(13)));

        session.OnProgress("out_time_us=6500000");
        session.OnProgress("out_time_us=4000000"); // Never goes backwards
        session.GetResumePoint().ShouldBe(new ResumePoint("b.mp4", TimeSpan.FromSeconds(1.5)));
    }

    [TestMethod]
    public void OnAir_NothingSent_IsNull()
    {
        var session = new Session(Start);
        session.OnProgress("frame=12");

        session.OnAir.ShouldBeNull();
    }

    [TestMethod]
    public void OnAir_PicksTheVideoOnAirAndHowFarIntoIt()
    {
        var session = new Session(start: null);
        session.Played("a.mp4", TimeSpan.Zero, seek: TimeSpan.FromSeconds(10));
        session.Played("b.mp4", TimeSpan.FromSeconds(5), TimeSpan.Zero);
        session.Played("c.mp4", TimeSpan.FromSeconds(9), TimeSpan.Zero); // Already fed, not yet on air

        session.OnProgress("out_time_us=3000000");
        session.OnAir.ShouldBe(("a.mp4", TimeSpan.FromSeconds(13)));

        session.OnProgress("out_time_us=6500000");
        session.OnAir.ShouldBe(("b.mp4", TimeSpan.FromSeconds(1.5)));
    }

    [TestMethod]
    public void OnAirChanged_RaisedOncePerVideo()
    {
        var session = new Session(null);
        var raised = new List<string>();
        session.OnAirChanged = raised.Add;
        session.Played("a.mp4", TimeSpan.Zero, TimeSpan.Zero);
        session.Played("b.mp4", TimeSpan.FromSeconds(2), TimeSpan.Zero);

        foreach (var microseconds in new[] { 500_000, 1_000_000, 2_500_000, 3_000_000 })
        {
            session.OnProgress($"out_time_us={microseconds}");
            session.OnProgress("progress=continue");
        }

        raised.ShouldBe(["a.mp4", "b.mp4"]);
    }
}
