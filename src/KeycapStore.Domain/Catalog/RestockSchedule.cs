namespace KeycapStore.Domain.Catalog;

public static class RestockSchedule
{
    public static readonly DateTimeOffset FirstCycleStartsAt = new(2027, 1, 4, 12, 0, 0, TimeSpan.Zero);

    public static readonly TimeSpan Interval = TimeSpan.FromDays(14);

    public static int? CycleAt(DateTimeOffset now) =>
        now < FirstCycleStartsAt ? null : (int)((now - FirstCycleStartsAt).Ticks / Interval.Ticks);

    public static DateTimeOffset StartOf(int cycle)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(cycle);

        return FirstCycleStartsAt + (Interval * cycle);
    }

    public static DateTimeOffset NextStartAfter(DateTimeOffset now) =>
        CycleAt(now) is { } cycle ? StartOf(cycle + 1) : FirstCycleStartsAt;
}
