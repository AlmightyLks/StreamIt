using Streamit.Engine;

namespace Streamit.Tests.Helpers;

/// <summary>
/// Runs livestreams in tests. Tests stop on a condition instead of after a fixed time,
/// which keeps them fast on quick machines and reliable on slow ones.
/// </summary>
internal static class TestStream
{
    /// <summary>
    /// How fast tests stream, as a multiple of real time. Only the speed test needs the real clock.
    /// </summary>
    public const double Rate = 8;

    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Streams until <paramref name="isDone"/> holds, checked every 100 ms, or until the stream ends by itself
    /// when there is no condition. Gives up after 30 seconds, so a broken stream fails its assertions instead of hanging.
    /// </summary>
    public static async Task RunUntilAsync(Livestream livestream, Func<Task<bool>>? isDone, CancellationToken ct, ResumePoint? resume = null)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(GiveUpAfter);
        var streaming = livestream.StartAsync(resume, cts.Token);

        if (isDone is not null)
        {
            while (!streaming.IsCompleted && !cts.IsCancellationRequested && !await isDone())
                await Task.WhenAny(streaming, Task.Delay(100, ct));

            await cts.CancelAsync();
        }

        try
        {
            await streaming;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
    }

    /// <summary>
    /// True once the file holds at least this many seconds of video, measured in stream time.
    /// </summary>
    public static async Task<bool> HasStreamTimeAsync(string path, double seconds, CancellationToken ct) =>
        File.Exists(path) && await Media.GetPacketTimesAsync(path, "v", ct) is [var first, .., var last] && last - first >= seconds;
}
