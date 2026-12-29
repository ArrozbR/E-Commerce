using KeycapStore.Domain.Catalog;

namespace KeycapStore.UnitTests.Catalog;

public class RestockScheduleTests
{
    private static readonly DateTimeOffset First = RestockSchedule.FirstCycleStartsAt;

    private static DateTimeOffset InBrasilia(DateTimeOffset moment) =>
        TimeZoneInfo.ConvertTime(moment, TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo"));

    [Fact]
    public void FirstCycle_StartsOnMonday4January2027_At9InBrasilia()
    {
        var local = InBrasilia(First);

        Assert.Equal(new DateTime(2027, 1, 4, 9, 0, 0), local.DateTime);
        Assert.Equal(DayOfWeek.Monday, local.DayOfWeek);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(26)]
    public void StartOf_EveryCycle_IsAMondayAt9InBrasilia_TwoWeeksAfterThePrevious(int cycle)
    {
        var local = InBrasilia(RestockSchedule.StartOf(cycle));

        Assert.Equal(DayOfWeek.Monday, local.DayOfWeek);
        Assert.Equal(9, local.Hour);
        Assert.Equal(0, local.Minute);
        Assert.Equal(TimeSpan.FromDays(14), RestockSchedule.StartOf(cycle) - RestockSchedule.StartOf(cycle - 1));
    }

    [Fact]
    public void CycleAt_BeforeTheFirstCycle_IsNull()
    {
        Assert.Null(RestockSchedule.CycleAt(First.AddSeconds(-1)));
    }

    [Fact]
    public void CycleAt_AtTheFirstCycleStart_IsZero()
    {
        Assert.Equal(0, RestockSchedule.CycleAt(First));
    }

    [Fact]
    public void CycleAt_OneSecondBeforeTheSecondCycle_IsStillZero()
    {
        Assert.Equal(0, RestockSchedule.CycleAt(First.AddDays(14).AddSeconds(-1)));
    }

    [Fact]
    public void CycleAt_AtTheSecondCycleStart_IsOne()
    {
        Assert.Equal(1, RestockSchedule.CycleAt(First.AddDays(14)));
    }

    [Fact]
    public void CycleAt_SameMomentInAnotherOffset_IsTheSameCycle()
    {
        var inBrasilia = new DateTimeOffset(2027, 1, 18, 9, 0, 0, TimeSpan.FromHours(-3));

        Assert.Equal(1, RestockSchedule.CycleAt(inBrasilia));
    }

    [Fact]
    public void NextStartAfter_BeforeTheFirstCycle_IsTheFirstCycle()
    {
        Assert.Equal(First, RestockSchedule.NextStartAfter(new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void NextStartAfter_DuringACycle_IsTheStartOfTheNextOne()
    {
        Assert.Equal(First.AddDays(14), RestockSchedule.NextStartAfter(First));
        Assert.Equal(First.AddDays(28), RestockSchedule.NextStartAfter(First.AddDays(20)));
    }

    [Fact]
    public void StartOf_NegativeCycle_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => RestockSchedule.StartOf(-1));
    }
}
