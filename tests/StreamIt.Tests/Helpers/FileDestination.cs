using StreamIt.Engine.Destinations;

namespace StreamIt.Tests.Helpers;

/// <summary>
/// Streams into an MPEG-TS file, so tests can inspect exactly what a viewer would receive.
/// Every packet is written at once, like a network destination, so the file shows what has been sent so far.
/// </summary>
internal sealed record FileDestination(string Path) : LivestreamDestination
{
    public override IEnumerable<string> GetOutputArguments() =>
    [
        "-flush_packets", "1",                  // Write each packet at once instead of in 256 KB blocks
        "-f", "mpegts",                         // Write MPEG-TS
        "-y",                                   // Overwrite the file if it exists
        Path,                                   // Output file
    ];
}
