using KeycapStore.Application.Orders;
using KeycapStore.Domain.Catalog;
using KeycapStore.Domain.Orders;
using KeycapStore.Infrastructure.Persistence;
using KeycapStore.IntegrationTests.Fixtures;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace KeycapStore.IntegrationTests.Orders;

public class AdminDashboardQueriesTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly ShippingAddress Curitiba =
        new("Bruno Lima", "Rua XV de Novembro", "200", null, "Centro", "Curitiba", "PR", "80020310");

    private static readonly Action<Order> Unpaid = _ => { };
    private static readonly Action<Order> Paid = o => o.ConfirmPayment();
    private static readonly Action<Order> Picking = o => { o.ConfirmPayment(); o.StartPicking(); };
    private static readonly Action<Order> Shipped = o => { Picking(o); o.MarkShipped("BR000000001BR"); };
    private static readonly Action<Order> Delivered = o => { Shipped(o); o.MarkDelivered(o.CreatedAt.AddDays(3)); };
    private static readonly Action<Order> Cancelled = o => { o.ConfirmPayment(); o.Cancel(); };
    private static readonly Action<Order> Refunded = o => { Cancelled(o); o.MarkRefunded(); };
    private static readonly Action<Order> OutOfStock = o => { o.Expire(); o.MarkOutOfStock($"pi_{Guid.NewGuid():N}"); };
    private static readonly Action<Order> Withdrawn = o => { Shipped(o); o.Withdraw(o.CreatedAt.AddDays(4)); };
    private static readonly Action<Order> AwaitingReturn = o => { Withdrawn(o); o.MarkRefunded(); };
    private static readonly Action<Order> Returned = o => { AwaitingReturn(o); o.ConfirmReturn(); };
    private static readonly Action<Order> Expired = o => o.Expire();
    private static readonly Action<Order> Failed = o => o.MarkFailed();

    private static DateTimeOffset Utc(int year, int month, int day, int hour, int minute = 0) =>
        new(year, month, day, hour, minute, 0, TimeSpan.Zero);

    private static async Task<Product> SaveProductAsync(
        WebApplicationFactory<Program> factory,
        string name,
        decimal price = 100m,
        int stock = 100,
        Action<Product>? change = null)
    {
        var product = new Product(name, price, stock, TestPackage.Standard);
        change?.Invoke(product);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Products.Add(product);
        await db.SaveChangesAsync();
        return product;
    }

    private static async Task<Order> SaveOrderAsync(
        WebApplicationFactory<Program> factory,
        DateTimeOffset createdAt,
        Action<Order> advance,
        params (Product Product, int Quantity)[] lines)
    {
        var order = new Order(
            $"painel-{Guid.NewGuid():N}",
            createdAt,
            lines.Select(l => new OrderItem(l.Product.Id, l.Product.Name, l.Product.Price, l.Quantity)),
            Curitiba,
            TestShipping.Pac);
        advance(order);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Orders.Add(order);
        await db.SaveChangesAsync();
        return order;
    }

    private static async Task<AdminDashboard> DashboardAsync(
        WebApplicationFactory<Program> factory,
        DateTimeOffset now,
        SalesView view = SalesView.Kept,
        DashboardPeriod period = DashboardPeriod.Last30Days)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IAdminDashboardQueries>().GetAsync(view, period, now);
    }

    private static async Task SaveOneOrderInEveryStatusAsync(WebApplicationFactory<Program> factory, Product kit, DateTimeOffset createdAt)
    {
        foreach (var advance in new[] { Paid, Picking, Shipped, Delivered, Cancelled, Refunded, OutOfStock, Withdrawn, AwaitingReturn, Returned, Unpaid, Expired, Failed })
        {
            await SaveOrderAsync(factory, createdAt, advance, (kit, 1));
        }
    }

    [Fact]
    public async Task GetAsync_KeptView_CountsOnlyOrdersThatStillStand()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var now = Utc(2031, 2, 10, 15);
        var kit = await SaveProductAsync(factory, "Kit Painel Valendo");
        await SaveOneOrderInEveryStatusAsync(factory, kit, now.AddHours(-1));

        var dashboard = await DashboardAsync(factory, now, SalesView.Kept);

        Assert.Equal(new SalesFigures(4, 4 * 115m), dashboard.Today.Sales);
        Assert.Equal(new SalesFigures(4, 4 * 115m), dashboard.InPeriod.Sales);
    }

    [Fact]
    public async Task GetAsync_AllPaidView_AddsTheUndoneOrders_AndShowsThemApart()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var now = Utc(2031, 3, 10, 15);
        var kit = await SaveProductAsync(factory, "Kit Painel Tudo");
        await SaveOneOrderInEveryStatusAsync(factory, kit, now.AddHours(-1));

        var dashboard = await DashboardAsync(factory, now, SalesView.AllPaid);

        Assert.Equal(new SalesFigures(10, 10 * 115m), dashboard.Today.Sales);
        Assert.Equal(new SalesFigures(6, 6 * 115m), dashboard.Today.Undone);
    }

    [Fact]
    public async Task GetAsync_Today_StartsAtMidnightInBrasilia_EvenWhenUtcIsAlreadyTomorrow()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var now = Utc(2031, 4, 11, 1);
        var kit = await SaveProductAsync(factory, "Kit Painel Meia-Noite");
        await SaveOrderAsync(factory, Utc(2031, 4, 10, 3), Paid, (kit, 1));
        await SaveOrderAsync(factory, Utc(2031, 4, 10, 2, 59), Paid, (kit, 1));

        var dashboard = await DashboardAsync(factory, now);

        Assert.Equal(1, dashboard.Today.Sales.Orders);
        Assert.Equal(2, dashboard.InPeriod.Sales.Orders);
    }

    [Fact]
    public async Task GetAsync_SevenDays_IncludesSixDaysBack_ButNotTheSeventh_InBrasilia()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var now = Utc(2031, 5, 21, 1);
        var kit = await SaveProductAsync(factory, "Kit Painel Sete Dias");
        await SaveOrderAsync(factory, Utc(2031, 5, 14, 3), Paid, (kit, 1));
        await SaveOrderAsync(factory, Utc(2031, 5, 14, 2, 59), Paid, (kit, 1));

        var sevenDays = await DashboardAsync(factory, now, period: DashboardPeriod.Last7Days);
        var thirtyDays = await DashboardAsync(factory, now, period: DashboardPeriod.Last30Days);

        Assert.Equal(1, sevenDays.InPeriod.Sales.Orders);
        Assert.Equal(2, thirtyDays.InPeriod.Sales.Orders);
    }

    [Fact]
    public async Task GetAsync_AllTime_IncludesOldOrders_ButNotLaterOnes()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var now = Utc(2030, 6, 15, 12);
        var kit = await SaveProductAsync(factory, "Kit Painel Desde Sempre");
        await SaveOrderAsync(factory, Utc(2028, 1, 10, 12), Paid, (kit, 1));
        await SaveOrderAsync(factory, now.AddHours(-1), Paid, (kit, 1));
        await SaveOrderAsync(factory, Utc(2030, 6, 16, 12), Paid, (kit, 1));

        var allTime = await DashboardAsync(factory, now, period: DashboardPeriod.AllTime);
        var thirtyDays = await DashboardAsync(factory, now, period: DashboardPeriod.Last30Days);

        Assert.Equal(2, allTime.InPeriod.Sales.Orders);
        Assert.Equal(1, thirtyDays.InPeriod.Sales.Orders);
    }

    [Fact]
    public async Task GetAsync_TopSellers_RankByUnits_ThenByRevenue_WithTheCurrentName()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var now = Utc(2031, 6, 20, 12);
        var cheap = await SaveProductAsync(factory, "Kit Painel Barato", price: 50m);
        var pricey = await SaveProductAsync(factory, "Kit Painel Caro", price: 80m);
        var few = await SaveProductAsync(factory, "Kit Painel Pouco", price: 500m);
        await SaveOrderAsync(factory, now.AddDays(-1), Paid, (cheap, 3), (few, 2));
        await SaveOrderAsync(factory, now.AddDays(-2), Delivered, (pricey, 3));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var product = await db.Products.SingleAsync(p => p.Id == cheap.Id);
            product.Update("Kit Painel Renomeado", product.Price);
            await db.SaveChangesAsync();
        }

        var dashboard = await DashboardAsync(factory, now);

        Assert.Equal([pricey.Id, cheap.Id, few.Id], dashboard.TopSellers.Select(t => t.ProductId));
        Assert.Equal(new TopSeller(pricey.Id, "Kit Painel Caro", 3, 240m), dashboard.TopSellers[0]);
        Assert.Equal("Kit Painel Renomeado", dashboard.TopSellers[1].Name);
    }

    [Fact]
    public async Task GetAsync_TopSellers_FollowTheView()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var now = Utc(2031, 7, 20, 12);
        var undone = await SaveProductAsync(factory, "Kit Painel Cancelado");
        var kept = await SaveProductAsync(factory, "Kit Painel Mantido");
        await SaveOrderAsync(factory, now.AddDays(-1), Cancelled, (undone, 5));
        await SaveOrderAsync(factory, now.AddDays(-1), Paid, (kept, 1));

        var keptView = await DashboardAsync(factory, now, SalesView.Kept);
        var allPaidView = await DashboardAsync(factory, now, SalesView.AllPaid);

        Assert.Equal([kept.Id], keptView.TopSellers.Select(t => t.ProductId));
        Assert.Equal([undone.Id, kept.Id], allPaidView.TopSellers.Select(t => t.ProductId));
    }

    [Fact]
    public async Task GetAsync_TopSellers_ShowAtMostFive()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var now = Utc(2031, 8, 20, 12);
        var kits = new List<Product>();
        for (var units = 1; units <= 6; units++)
        {
            var kit = await SaveProductAsync(factory, $"Kit Painel Top {units}");
            await SaveOrderAsync(factory, now.AddDays(-1), Paid, (kit, units));
            kits.Add(kit);
        }

        var dashboard = await DashboardAsync(factory, now);

        Assert.Equal(kits.Skip(1).Reverse().Select(k => k.Id), dashboard.TopSellers.Select(t => t.ProductId));
    }

    [Fact]
    public async Task GetAsync_Queue_CountsTheCurrentOrdersOfEachStage()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var now = Utc(2035, 1, 20, 12);
        var kit = await SaveProductAsync(factory, "Kit Painel Fila");
        var before = (await DashboardAsync(factory, now)).Queue;

        foreach (var advance in new[] { Paid, Picking, Picking, Shipped, AwaitingReturn, Delivered, Withdrawn })
        {
            await SaveOrderAsync(factory, now.AddDays(-40), advance, (kit, 1));
        }

        var after = (await DashboardAsync(factory, now)).Queue;

        Assert.Equal(
            new ShippingQueueCounts(1, 2, 1, 1),
            new ShippingQueueCounts(
                after.ToPick - before.ToPick,
                after.Picking - before.Picking,
                after.Shipped - before.Shipped,
                after.ReturnsToConfirm - before.ReturnsToConfirm));
    }

    [Fact]
    public async Task GetAsync_OrderWithACoupon_CountsWhatWasCharged_InSalesTopSellersAndAttention()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var now = Utc(2033, 9, 10, 15);
        var kit = await SaveProductAsync(factory, "Kit Painel Cupom");
        var paid = new Order($"painel-{Guid.NewGuid():N}", now.AddHours(-1), [new OrderItem(kit.Id, kit.Name, kit.Price, 2)], Curitiba, TestShipping.Pac, coupon: Coupon.FirstPurchase);
        paid.ConfirmPayment();
        var cancelled = new Order($"painel-{Guid.NewGuid():N}", now.AddHours(-2), [new OrderItem(kit.Id, kit.Name, kit.Price, 1)], Curitiba, TestShipping.Pac, coupon: Coupon.FirstPurchase);
        Cancelled(cancelled);
        foreach (var order in new[] { paid, cancelled })
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Orders.Add(order);
            await db.SaveChangesAsync();
        }

        var dashboard = await DashboardAsync(factory, now);

        Assert.Equal(new SalesFigures(1, 195m), dashboard.Today.Sales);
        Assert.Equal(180m, Assert.Single(dashboard.TopSellers, t => t.ProductId == kit.Id).Revenue);
        Assert.Equal(105m, Assert.Single(dashboard.NeedsAttention, o => o.Id == cancelled.Id).Total);
    }

    [Fact]
    public async Task GetAsync_NeedsAttention_ListsPaidOrdersWaitingForARefund_OldestFirst()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var now = Utc(2035, 6, 20, 12);
        var kit = await SaveProductAsync(factory, "Kit Painel Atenção");
        var withdrawn = await SaveOrderAsync(factory, now.AddDays(-3), Withdrawn, (kit, 1));
        var outOfStock = await SaveOrderAsync(factory, now.AddDays(-2), OutOfStock, (kit, 1));
        var cancelled = await SaveOrderAsync(factory, now.AddDays(-1), Cancelled, (kit, 1));
        var paid = await SaveOrderAsync(factory, now.AddDays(-1), Paid, (kit, 1));
        var refunded = await SaveOrderAsync(factory, now.AddDays(-1), Refunded, (kit, 1));

        var ids = (await DashboardAsync(factory, now)).NeedsAttention.Select(o => o.Id).ToList();

        Assert.Equal([withdrawn.Id, outOfStock.Id, cancelled.Id], ids.Where(id => id == withdrawn.Id || id == outOfStock.Id || id == cancelled.Id));
        Assert.DoesNotContain(paid.Id, ids);
        Assert.DoesNotContain(refunded.Id, ids);
    }

    [Fact]
    public async Task GetAsync_LowStock_ListsActiveRegularKitsAtOrBelowTheLimit_EmptyFirst()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var now = Utc(2031, 11, 20, 12);
        var three = await SaveProductAsync(factory, "Kit Painel Três", stock: Product.LowStockThreshold);
        var empty = await SaveProductAsync(factory, "Kit Painel Zero", stock: 0);
        var two = await SaveProductAsync(factory, "Kit Painel Dois", stock: 2);
        var four = await SaveProductAsync(factory, "Kit Painel Quatro", stock: Product.LowStockThreshold + 1);
        var inactive = await SaveProductAsync(factory, "Kit Painel Inativo", stock: 1, change: p => p.Deactivate());
        var preOrder = Product.ForPreOrder("Kit Painel Pré-venda", 100m, 1, TestPackage.Standard, new PreOrder(now.AddDays(10), now.AddDays(40), 1), now);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Products.Add(preOrder);
            await db.SaveChangesAsync();
        }

        var ids = (await DashboardAsync(factory, now)).LowStock.Select(p => p.Id).ToList();

        Assert.Equal([empty.Id, two.Id, three.Id], ids.Where(id => id == empty.Id || id == two.Id || id == three.Id));
        Assert.DoesNotContain(four.Id, ids);
        Assert.DoesNotContain(inactive.Id, ids);
        Assert.DoesNotContain(preOrder.Id, ids);
    }
}
