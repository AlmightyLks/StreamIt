using Shouldly;
using StreamIt.Engine;

namespace StreamIt.Tests;

[TestClass]
public sealed class LogEntryTests
{
    [TestMethod]
    public void ToString_FillsInValuesWithTheirFormats()
    {
        var entry = new LogEntry(LogSeverity.Information, "Playing {Video} at {Offset:hh\\:mm\\:ss}, {Delay:0.###} s",
            "a {0}.mp4", TimeSpan.FromSeconds(3661.5), 0.05);

        entry.ToString().ShouldBe("Playing a {0}.mp4 at 01:01:01, 0.05 s");
    }

    [TestMethod]
    public void ToString_MissingValue_IsLeftEmpty()
    {
        new LogEntry(LogSeverity.Warning, "Got {Thing}.", [null]).ToString().ShouldBe("Got .");
    }
}
