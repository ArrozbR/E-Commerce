using KeycapStore.Application.Catalog;
using KeycapStore.Infrastructure.Persistence;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace KeycapStore.IntegrationTests.Fixtures;

public static class StockLedger
{
    public static async Task<List<(StockMovementReason Reason, int Quantity)>> MovementsAsync(WebApplicationFactory<Program> factory, Guid productId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var movements = await db.StockMovements
            .AsNoTracking()
            .Where(m => m.ProductId == productId)
            .Select(m => new { m.Reason, m.Quantity })
            .ToListAsync();

        return [.. movements.Select(m => (m.Reason, m.Quantity)).OrderBy(m => m.Reason).ThenBy(m => m.Quantity)];
    }

    public static async Task<List<Guid?>> OrdersOfAsync(WebApplicationFactory<Program> factory, Guid productId, StockMovementReason reason)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        return await db.StockMovements
            .AsNoTracking()
            .Where(m => m.ProductId == productId && m.Reason == reason)
            .Select(m => m.OrderId)
            .ToListAsync();
    }

    public static async Task AssertBalancedAsync(WebApplicationFactory<Program> factory, Guid productId, int stockBeforeTheStatement = 0)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var stock = await db.Products.Where(p => p.Id == productId).Select(p => p.Stock).SingleAsync();
        var total = await db.StockMovements.Where(m => m.ProductId == productId).SumAsync(m => m.Quantity);

        Assert.True(stock == stockBeforeTheStatement + total,
            $"Estoque {stock}, mas o extrato explica {stockBeforeTheStatement} + {total} = {stockBeforeTheStatement + total}.");
    }
}
