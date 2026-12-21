using KeycapStore.Application.Orders;

namespace KeycapStore.UnitTests.Orders;

public class SalesCalendarTests
{
    private static DateTimeOffset Utc(int day, int hour, int minute = 0) => new(2031, 5, day, hour, minute, 0, TimeSpan.Zero);

    [Fact]
    public void StartOfDay_DuringTheDay_IsMidnightInBrasiliaAtThreeUtc()
    {
        Assert.Equal(Utc(10, 3), SalesCalendar.StartOfDay(Utc(10, 3)));
        Assert.Equal(Utc(10, 3), SalesCalendar.StartOfDay(Utc(10, 23, 59)));
    }

    [Fact]
    public void StartOfDay_BeforeThreeUtc_IsThePreviousDayInBrasilia()
    {
        Assert.Equal(Utc(9, 3), SalesCalendar.StartOfDay(Utc(10, 2, 59)));
    }

    [Fact]
    public void StartOfDay_WithDayOffset_MovesWholeDays()
    {
        Assert.Equal(Utc(11, 3), SalesCalendar.StartOfDay(Utc(10, 12), 1));
        Assert.Equal(Utc(4, 3), SalesCalendar.StartOfDay(Utc(10, 12), -6));
    }

    [Fact]
    public void StartOfDay_Always_ReturnsUtc()
    {
        Assert.Equal(TimeSpan.Zero, SalesCalendar.StartOfDay(Utc(10, 12)).Offset);
    }

    [Fact]
    public void PeriodStart_CountsToday_AndAllTimeHasNoStart()
    {
        Assert.Equal(Utc(4, 3), SalesCalendar.PeriodStart(DashboardPeriod.Last7Days, Utc(10, 12)));
        Assert.Equal(new DateTimeOffset(2031, 4, 11, 3, 0, 0, TimeSpan.Zero), SalesCalendar.PeriodStart(DashboardPeriod.Last30Days, Utc(10, 12)));
        Assert.Null(SalesCalendar.PeriodStart(DashboardPeriod.AllTime, Utc(10, 12)));
    }
}
