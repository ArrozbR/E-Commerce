using KeycapStore.Application.Orders;
using KeycapStore.Domain.Orders;

namespace KeycapStore.UnitTests.Orders;

public class SalesStatusesTests
{
    private static readonly OrderStatus[] NeverPaid =
        [OrderStatus.AwaitingPayment, OrderStatus.AwaitingConfirmation, OrderStatus.Expired, OrderStatus.Failed];

    [Fact]
    public void Classification_EveryOrderStatus_IsKeptUndoneOrNeverPaidExactlyOnce()
    {
        var classified = SalesStatuses.Kept.Concat(SalesStatuses.Undone).Concat(NeverPaid).ToList();

        Assert.Equal(classified.Count, classified.Distinct().Count());
        Assert.Equal(Enum.GetValues<OrderStatus>().OrderBy(s => s), classified.OrderBy(s => s));
    }

    [Fact]
    public void AllPaid_Always_IsKeptPlusUndone()
    {
        Assert.Equal(SalesStatuses.Kept.Concat(SalesStatuses.Undone).OrderBy(s => s), SalesStatuses.AllPaid.OrderBy(s => s));
    }

    [Fact]
    public void For_EachView_ReturnsItsStatuses()
    {
        Assert.Same(SalesStatuses.Kept, SalesStatuses.For(SalesView.Kept));
        Assert.Same(SalesStatuses.AllPaid, SalesStatuses.For(SalesView.AllPaid));
    }
}
