using KeycapStore.Application.Orders;
using KeycapStore.Domain.Catalog;
using KeycapStore.Domain.Orders;
using KeycapStore.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

namespace KeycapStore.Infrastructure.Orders;

internal sealed class AdminDashboardQueries(AppDbContext db) : IAdminDashboardQueries
{
    private const int TopSellersShown = 5;

    private static readonly OrderStatus[] QueueStatuses =
        [OrderStatus.Paid, OrderStatus.Picking, OrderStatus.Shipped, OrderStatus.AwaitingReturn];

    private static readonly OrderStatus[] AttentionStatuses =
        [OrderStatus.PaidOutOfStock, OrderStatus.Cancelled, OrderStatus.Withdrawn];

    public async Task<AdminDashboard> GetAsync(SalesView view, DashboardPeriod period, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var todayStart = SalesCalendar.StartOfDay(now);
        var tomorrowStart = SalesCalendar.StartOfDay(now, 1);
        var periodStart = SalesCalendar.PeriodStart(period, now);
        var counted = SalesStatuses.For(view);

        var sales = await PaidOrdersIn(periodStart, tomorrowStart, SalesStatuses.AllPaid)
            .Select(o => new SaleRow(o.Status, o.CreatedAt, o.Items.Sum(i => (i.UnitPrice - i.UnitDiscount) * i.Quantity) + o.ShippingFee))
            .ToListAsync(cancellationToken);

        SalesSummary Summarize(IEnumerable<SaleRow> rows) => new(
            Figures(rows.Where(r => counted.Contains(r.Status))),
            Figures(rows.Where(r => SalesStatuses.Undone.Contains(r.Status))));

        return new AdminDashboard(
            view,
            period,
            Summarize(sales.Where(r => r.CreatedAt >= todayStart)),
            Summarize(sales),
            await TopSellersAsync(periodStart, tomorrowStart, counted, cancellationToken),
            await QueueAsync(cancellationToken),
            await NeedsAttentionAsync(cancellationToken),
            await LowStockAsync(cancellationToken));
    }

    private IQueryable<Order> PaidOrdersIn(DateTimeOffset? from, DateTimeOffset until, OrderStatus[] statuses)
    {
        var orders = db.Orders.AsNoTracking().Where(o => statuses.Contains(o.Status) && o.CreatedAt < until);

        return from is { } start ? orders.Where(o => o.CreatedAt >= start) : orders;
    }

    private static SalesFigures Figures(IEnumerable<SaleRow> rows)
    {
        var list = rows.ToList();
        return list.Count == 0 ? SalesFigures.None : new SalesFigures(list.Count, list.Sum(r => r.Amount));
    }

    private async Task<IReadOnlyList<TopSeller>> TopSellersAsync(
        DateTimeOffset? from,
        DateTimeOffset until,
        OrderStatus[] statuses,
        CancellationToken cancellationToken)
    {
        var lines = await PaidOrdersIn(from, until, statuses)
            .SelectMany(o => o.Items)
            .GroupBy(i => i.ProductId)
            .Select(g => new
            {
                ProductId = g.Key,
                Units = g.Sum(i => i.Quantity),
                Revenue = g.Sum(i => (i.UnitPrice - i.UnitDiscount) * i.Quantity),
                SnapshotName = g.Max(i => i.ProductName)!,
            })
            .ToListAsync(cancellationToken);

        var ids = lines.Select(l => l.ProductId).ToList();
        var names = await db.Products.AsNoTracking()
            .Where(p => ids.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Name, cancellationToken);

        return lines
            .Select(l => new TopSeller(l.ProductId, names.GetValueOrDefault(l.ProductId, l.SnapshotName), l.Units, l.Revenue))
            .OrderByDescending(t => t.Units)
            .ThenByDescending(t => t.Revenue)
            .ThenBy(t => t.Name, StringComparer.CurrentCulture)
            .Take(TopSellersShown)
            .ToList();
    }

    private async Task<ShippingQueueCounts> QueueAsync(CancellationToken cancellationToken)
    {
        var counts = await db.Orders.AsNoTracking()
            .Where(o => QueueStatuses.Contains(o.Status))
            .GroupBy(o => o.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(c => c.Status, c => c.Count, cancellationToken);

        return new ShippingQueueCounts(
            counts.GetValueOrDefault(OrderStatus.Paid),
            counts.GetValueOrDefault(OrderStatus.Picking),
            counts.GetValueOrDefault(OrderStatus.Shipped),
            counts.GetValueOrDefault(OrderStatus.AwaitingReturn));
    }

    private async Task<IReadOnlyList<AttentionOrder>> NeedsAttentionAsync(CancellationToken cancellationToken) =>
        await db.Orders.AsNoTracking()
            .Where(o => AttentionStatuses.Contains(o.Status))
            .OrderBy(o => o.CreatedAt)
            .Select(o => new AttentionOrder(o.Id, o.Status, o.CreatedAt, o.Items.Sum(i => (i.UnitPrice - i.UnitDiscount) * i.Quantity) + o.ShippingFee))
            .ToListAsync(cancellationToken);

    private async Task<IReadOnlyList<LowStockProduct>> LowStockAsync(CancellationToken cancellationToken) =>
        await db.Products.AsNoTracking()
            .Where(p => p.IsActive && p.PreOrderEndsAt == null && p.Stock <= Product.LowStockThreshold)
            .OrderBy(p => p.Stock)
            .ThenBy(p => p.Name)
            .Select(p => new LowStockProduct(p.Id, p.Name, p.Stock))
            .ToListAsync(cancellationToken);

    private sealed record SaleRow(OrderStatus Status, DateTimeOffset CreatedAt, decimal Amount);
}
