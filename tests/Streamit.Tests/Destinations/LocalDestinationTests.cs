using Shouldly;
using Streamit.Engine.Destinations;

namespace Streamit.Tests.Destinations;

[TestClass]
public sealed class LocalDestinationTests
{
    [TestMethod]
    public void GetOutputArguments_DefaultPort_UsesUdpPort1234()
    {
        new LocalDestination().GetOutputArguments()
            .ShouldBe(["-f", "mpegts", "udp://127.0.0.1:1234?pkt_size=1316"]);
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(5678)]
    [DataRow(65535)]
    public void GetOutputArguments_CustomPort_UsesThatPort(int port)
    {
        new LocalDestination(port).GetOutputArguments()
            .ShouldBe(["-f", "mpegts", $"udp://127.0.0.1:{port}?pkt_size=1316"]);
    }

    [TestMethod]
    public void Equality_ComparesPort()
    {
        new LocalDestination(1234).ShouldBe(new LocalDestination());
        new LocalDestination(1234).ShouldNotBe(new LocalDestination(1235));
    }
}
