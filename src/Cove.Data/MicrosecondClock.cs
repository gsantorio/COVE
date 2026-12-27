namespace Cove.Data;

/// <summary>
/// The time as the database keeps it: in whole microseconds. .NET counts in tenths of one, so a time held in memory would otherwise
/// differ from the same time read back, and a comparison of the two would fail without a word.
/// </summary>
public sealed class MicrosecondClock : TimeProvider
{
    public static readonly MicrosecondClock Instance = new();

    public override DateTimeOffset GetUtcNow() => Whole(base.GetUtcNow());

    public static DateTimeOffset Whole(DateTimeOffset time) => time.AddTicks(-(time.Ticks % TimeSpan.TicksPerMicrosecond));
}
