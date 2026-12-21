using KeycapStore.Domain.Orders;

namespace KeycapStore.Application.Orders;

public enum SalesView
{
    Kept,
    AllPaid,
}

public enum DashboardPeriod
{
    Last7Days,
    Last30Days,
    AllTime,
}

public sealed record SalesFigures(int Orders, decimal Amount)
{
    public static readonly SalesFigures None = new(0, 0m);
}

public sealed record SalesSummary(SalesFigures Sales, SalesFigures Undone);

public sealed record TopSeller(Guid ProductId, string Name, int Units, decimal Revenue);

public sealed record ShippingQueueCounts(int ToPick, int Picking, int Shipped, int ReturnsToConfirm);

public sealed record AttentionOrder(Guid Id, OrderStatus Status, DateTimeOffset CreatedAt, decimal Total);

public sealed record LowStockProduct(Guid Id, string Name, int Stock);

public sealed record AdminDashboard(
    SalesView View,
    DashboardPeriod Period,
    SalesSummary Today,
    SalesSummary InPeriod,
    IReadOnlyList<TopSeller> TopSellers,
    ShippingQueueCounts Queue,
    IReadOnlyList<AttentionOrder> NeedsAttention,
    IReadOnlyList<LowStockProduct> LowStock);

public interface IAdminDashboardQueries
{
    Task<AdminDashboard> GetAsync(SalesView view, DashboardPeriod period, DateTimeOffset now, CancellationToken cancellationToken = default);
}
