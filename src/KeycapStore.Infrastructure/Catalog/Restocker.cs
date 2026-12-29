using KeycapStore.Application.Catalog;
using KeycapStore.Domain.Catalog;
using KeycapStore.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using Npgsql;

namespace KeycapStore.Infrastructure.Catalog;

internal sealed class Restocker(AppDbContext db, TimeProvider clock, ILogger<Restocker> logger) : IRestocker
{
    public async Task<int> RestockAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        if (RestockSchedule.CycleAt(now) is not { } cycle)
        {
            return 0;
        }

        if (await db.RestockCycles.AnyAsync(c => c.Number == cycle, cancellationToken))
        {
            return 0;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        db.RestockCycles.Add(new RestockCycle(cycle, now));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return 0;
        }

        var kits = await db.Products
            .FromSql($"""
                SELECT * FROM products
                WHERE "RestockLevel" IS NOT NULL AND "IsActive" AND "PreOrderEndsAt" IS NULL AND "Stock" < "RestockLevel"
                ORDER BY "Id"
                FOR UPDATE
                """)
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        foreach (var kit in kits)
        {
            var quantity = kit.RestockLevel!.Value - kit.Stock;

            await db.Products
                .Where(p => p.Id == kit.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Stock, p => p.Stock + quantity), cancellationToken);
            db.RecordStockMovement(kit.Id, quantity, StockMovementReason.Restocked, now);
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        logger.LogInformation("Reposição do ciclo {Cycle}: {Kits} kits completados até o nível", cycle, kits.Count);

        return kits.Count;
    }
}
