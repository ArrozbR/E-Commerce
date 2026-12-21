using KeycapStore.Domain.Orders;

namespace KeycapStore.Application.Orders;

public static class SalesStatuses
{
    public static readonly OrderStatus[] Kept =
        [OrderStatus.Paid, OrderStatus.Picking, OrderStatus.Shipped, OrderStatus.Delivered];

    public static readonly OrderStatus[] Undone =
    [
        OrderStatus.PaidOutOfStock,
        OrderStatus.Cancelled,
        OrderStatus.Refunded,
        OrderStatus.Withdrawn,
        OrderStatus.AwaitingReturn,
        OrderStatus.Returned,
    ];

    public static readonly OrderStatus[] AllPaid = [.. Kept, .. Undone];

    public static OrderStatus[] For(SalesView view) => view == SalesView.AllPaid ? AllPaid : Kept;
}
