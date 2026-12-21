namespace KeycapStore.Application.Orders;

public static class SalesCalendar
{
    private static readonly TimeZoneInfo Brasilia = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");

    public static DateTimeOffset StartOfDay(DateTimeOffset now, int dayOffset = 0)
    {
        var day = TimeZoneInfo.ConvertTime(now, Brasilia).Date.AddDays(dayOffset);

        return new DateTimeOffset(day, Brasilia.GetUtcOffset(day)).ToUniversalTime();
    }

    public static DateTimeOffset? PeriodStart(DashboardPeriod period, DateTimeOffset now) => period switch
    {
        DashboardPeriod.Last7Days => StartOfDay(now, -6),
        DashboardPeriod.Last30Days => StartOfDay(now, -29),
        _ => null,
    };
}
