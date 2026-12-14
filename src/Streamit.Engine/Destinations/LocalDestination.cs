namespace Streamit.Engine.Destinations;

public record LocalDestination(int Port = 1234) : LivestreamDestination
{
    public override IEnumerable<string> GetOutputArguments() =>
    [
        "-f", "mpegts",                                 // Send MPEG-TS, which VLC can play from UDP
        $"udp://127.0.0.1:{Port}?pkt_size=1316",        // To this PC; 1316 bytes = 7 TS packets per datagram
    ];
}