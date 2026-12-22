namespace StreamIt.Tests.Helpers;

/// <summary>A wall clock tests set by hand, for what expires at a time of day, such as a token.</summary>
public sealed class WallClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;
}
