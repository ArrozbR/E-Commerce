using KeycapStore.Application.Catalog;
using KeycapStore.Domain.Catalog;
using KeycapStore.Infrastructure.Persistence;
using KeycapStore.IntegrationTests.Fixtures;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace KeycapStore.IntegrationTests.Catalog;

public class RestockerTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static async Task<Guid> SaveKitAsync(WebApplicationFactory<Program> factory, string name, int stock, int? level, bool onSale = true)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var products = scope.ServiceProvider.GetRequiredService<IProductAdminService>();
        var productId = await products.CreateAsync(name, 100m, stock, TestPackage.Standard);
        await products.ChangeRestockLevelAsync(productId, level);
        if (!onSale)
        {
            await products.DeactivateAsync(productId);
        }

        return productId;
    }

    private static async Task<int> RestockAsync(WebApplicationFactory<Program> factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IRestocker>().RestockAsync();
    }

    private static async Task<int> StockAsync(WebApplicationFactory<Program> factory, Guid productId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Products.Where(p => p.Id == productId).Select(p => p.Stock).SingleAsync();
    }

    private static async Task AdjustAsync(WebApplicationFactory<Program> factory, Guid productId, int delta)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IProductAdminService>().AdjustStockAsync(productId, delta);
    }

    [Fact]
    public async Task Restock_BeforeTheFirstCycle_DoesNothing()
    {
        var clock = new FixedClock(RestockSchedule.FirstCycleStartsAt.AddMinutes(-1));
        await using var factory = await postgres.CreateMigratedFactoryAsync(clock);
        var kit = await SaveKitAsync(factory, "Kit Antes Do Primeiro Ciclo", stock: 7, level: 20);

        Assert.Equal(0, await RestockAsync(factory));

        Assert.Equal(7, await StockAsync(factory, kit));
        Assert.Equal([(StockMovementReason.Created, 7)], await StockLedger.MovementsAsync(factory, kit));
    }

    [Fact]
    public async Task Restock_InACycle_FillsOnlyTheKitsOnSaleBelowTheirLevel_AndRecordsIt()
    {
        var clock = new FixedClock(RestockSchedule.StartOf(0).AddDays(3));
        await using var factory = await postgres.CreateMigratedFactoryAsync(clock);
        var below = await SaveKitAsync(factory, "Kit Abaixo Do Nivel", stock: 7, level: 20);
        var soldOut = await SaveKitAsync(factory, "Kit Esgotado Com Nivel", stock: 0, level: 5);
        var atLevel = await SaveKitAsync(factory, "Kit No Nivel", stock: 20, level: 20);
        var above = await SaveKitAsync(factory, "Kit Acima Do Nivel", stock: 25, level: 20);
        var withoutLevel = await SaveKitAsync(factory, "Kit Sem Nivel", stock: 0, level: null);
        var offSale = await SaveKitAsync(factory, "Kit Fora De Venda Com Nivel", stock: 3, level: 20, onSale: false);
        var preOrder = await TestPreOrders.SaveOpenAsync(factory, "Kit Pre-venda Com Nivel Forcado", slots: 10, minimum: 1);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Products.Where(p => p.Id == preOrder)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.RestockLevel, 50));
        }

        Assert.True(await RestockAsync(factory) >= 2);

        Assert.Equal(20, await StockAsync(factory, below));
        Assert.Equal([(StockMovementReason.Created, 7), (StockMovementReason.Restocked, 13)], await StockLedger.MovementsAsync(factory, below));
        await StockLedger.AssertBalancedAsync(factory, below);
        Assert.Equal(5, await StockAsync(factory, soldOut));
        Assert.Equal([(StockMovementReason.Restocked, 5)], await StockLedger.MovementsAsync(factory, soldOut));
        await StockLedger.AssertBalancedAsync(factory, soldOut);
        Assert.Equal(20, await StockAsync(factory, atLevel));
        Assert.Equal(25, await StockAsync(factory, above));
        Assert.Equal(0, await StockAsync(factory, withoutLevel));
        Assert.Equal(3, await StockAsync(factory, offSale));
        Assert.Equal(10, await StockAsync(factory, preOrder));
        foreach (var untouched in new[] { atLevel, above, withoutLevel, offSale, preOrder })
        {
            Assert.DoesNotContain(await StockLedger.MovementsAsync(factory, untouched), m => m.Reason == StockMovementReason.Restocked);
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var list = await scope.ServiceProvider.GetRequiredService<IProductAdminService>().ListAsync();
            Assert.Equal(new LastRestock(clock.Now, 13), list.Single(p => p.Id == below).LastRestock);
            Assert.Equal(20, list.Single(p => p.Id == below).RestockLevel);
            Assert.Null(list.Single(p => p.Id == atLevel).LastRestock);
        }
    }

    [Fact]
    public async Task Restock_SameCycleTwice_RestocksOnce_AndTheNextCycleRestocksAgain()
    {
        var clock = new FixedClock(RestockSchedule.StartOf(1).AddMinutes(1));
        await using var factory = await postgres.CreateMigratedFactoryAsync(clock);
        var kit = await SaveKitAsync(factory, "Kit Duas Rodadas", stock: 4, level: 10);

        await RestockAsync(factory);
        await AdjustAsync(factory, kit, -3);
        clock.Now = RestockSchedule.StartOf(2).AddMinutes(-1);
        Assert.Equal(0, await RestockAsync(factory));

        Assert.Equal(7, await StockAsync(factory, kit));

        clock.Now = RestockSchedule.StartOf(2).AddMinutes(1);
        await RestockAsync(factory);

        Assert.Equal(10, await StockAsync(factory, kit));
        Assert.Equal(
            [(StockMovementReason.Created, 4), (StockMovementReason.Adjusted, -3), (StockMovementReason.Restocked, 3), (StockMovementReason.Restocked, 6)],
            await StockLedger.MovementsAsync(factory, kit));
        await StockLedger.AssertBalancedAsync(factory, kit);
    }

    [Fact]
    public async Task Restock_FiveRoundsAtTheSameTime_RestockOnce()
    {
        var clock = new FixedClock(RestockSchedule.StartOf(3).AddMinutes(1));
        await using var factory = await postgres.CreateMigratedFactoryAsync(clock);
        var kit = await SaveKitAsync(factory, "Kit Rodadas Simultaneas", stock: 10, level: 30);

        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => RestockAsync(factory)));

        Assert.Single(results, r => r > 0);
        Assert.Equal(30, await StockAsync(factory, kit));
        Assert.Equal([(StockMovementReason.Created, 10), (StockMovementReason.Restocked, 20)], await StockLedger.MovementsAsync(factory, kit));
        await StockLedger.AssertBalancedAsync(factory, kit);
        await using var scope = factory.Services.CreateAsyncScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<AppDbContext>().RestockCycles.CountAsync(c => c.Number == 3));
    }
}
