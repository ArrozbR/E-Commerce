using KeycapStore.Application.Catalog;
using KeycapStore.Infrastructure.Persistence;
using KeycapStore.IntegrationTests.Fixtures;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace KeycapStore.IntegrationTests.Catalog;

public class StockMovementsMigrationTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Migration_GivesEveryKitWithStock_AnOpeningBalanceEqualToItsStock()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(postgres.Container.GetConnectionString())
            .Options;
        var withStock = Guid.NewGuid();
        var soldOut = Guid.NewGuid();

        await using (var db = new AppDbContext(options))
        {
            await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync("AddOutboxEmailToAddress");
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO products ("Id", "Name", "Price", "Stock", "IsActive", "WeightKg", "WidthCm", "HeightCm", "LengthCm", "PaletteKeys", "PaletteLegends", "PaletteAccent", "KitKind")
                VALUES ({withStock}, 'Kit Antigo Com Estoque', 100, 7, true, 0.8, 30, 6, 20, '#e4e4e7', '#3f3f46', '#a1a1aa', 'Base'),
                       ({soldOut}, 'Kit Antigo Esgotado', 100, 0, true, 0.8, 30, 6, 20, '#e4e4e7', '#3f3f46', '#a1a1aa', 'Base')
                """);
            await db.Database.MigrateAsync();
        }

        await using (var db = new AppDbContext(options))
        {
            var opening = await db.StockMovements.AsNoTracking().Where(m => m.ProductId == withStock).ToListAsync();
            var movement = Assert.Single(opening);
            Assert.Equal(StockMovementReason.OpeningBalance, movement.Reason);
            Assert.Equal(7, movement.Quantity);
            Assert.Null(movement.OrderId);

            Assert.False(await db.StockMovements.AnyAsync(m => m.ProductId == soldOut));

            var unbalanced = await db.Products
                .Where(p => p.Stock != db.StockMovements.Where(m => m.ProductId == p.Id).Sum(m => m.Quantity))
                .Select(p => p.Name)
                .ToListAsync();
            Assert.Empty(unbalanced);
        }
    }
}
