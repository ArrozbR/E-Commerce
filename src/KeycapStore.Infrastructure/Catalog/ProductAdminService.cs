using KeycapStore.Application.Catalog;
using KeycapStore.Domain.Catalog;
using KeycapStore.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

namespace KeycapStore.Infrastructure.Catalog;

internal sealed class ProductAdminService(AppDbContext db, TimeProvider clock) : IProductAdminService
{
    public async Task<IReadOnlyList<AdminProductView>> ListAsync(CancellationToken cancellationToken = default)
    {
        var products = await db.Products
            .AsNoTracking()
            .OrderBy(p => p.Name)
            .ToListAsync(cancellationToken);

        var restocks = await db.StockMovements
            .AsNoTracking()
            .Where(m => m.Reason == StockMovementReason.Restocked
                && !db.StockMovements.Any(later => later.ProductId == m.ProductId
                    && later.Reason == StockMovementReason.Restocked
                    && later.OccurredAt > m.OccurredAt))
            .Select(m => new { m.ProductId, m.OccurredAt, m.Quantity })
            .ToListAsync(cancellationToken);
        var lastRestock = restocks
            .GroupBy(r => r.ProductId)
            .ToDictionary(g => g.Key, g => new LastRestock(g.First().OccurredAt, g.First().Quantity));

        return [.. products.Select(p => new AdminProductView(p.Id, p.Name, p.Price, p.Stock, p.IsActive, p.WeightKg, p.WidthCm, p.HeightCm, p.LengthCm, p.PreOrder, p.PreOrderOutcome, p.Palette, p.KitKind, p.RestockLevel, lastRestock.GetValueOrDefault(p.Id)))];
    }

    public async Task<Guid> CreateAsync(string name, decimal price, int stock, ProductPackage package, CancellationToken cancellationToken = default)
    {
        var product = new Product(name, price, stock, package);

        db.Products.Add(product);
        RecordCreation(product);
        await db.SaveChangesAsync(cancellationToken);

        return product.Id;
    }

    public async Task<Guid> CreatePreOrderAsync(string name, decimal price, int slots, ProductPackage package, PreOrder preOrder, CancellationToken cancellationToken = default)
    {
        var product = Product.ForPreOrder(name, price, slots, package, preOrder, clock.GetUtcNow());

        db.Products.Add(product);
        RecordCreation(product);
        await db.SaveChangesAsync(cancellationToken);

        return product.Id;
    }

    public async Task ReschedulePreOrderAsync(Guid productId, DateTimeOffset endsAt, DateTimeOffset shipsAt, CancellationToken cancellationToken = default)
    {
        var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(p => p.Id == productId, cancellationToken)
            ?? throw new ProductNotFoundException(productId);

        product.ReschedulePreOrder(endsAt, shipsAt, clock.GetUtcNow());

        var saved = await db.Products
            .Where(p => p.Id == productId && p.PreOrderOutcome == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(p => p.PreOrderEndsAt, product.PreOrderEndsAt)
                .SetProperty(p => p.PreOrderShipsAt, product.PreOrderShipsAt), cancellationToken);

        if (saved == 0)
        {
            throw new InvalidOperationException("A pré-venda já foi fechada.");
        }
    }

    public Task UpdateAsync(Guid productId, string name, decimal price, ProductPackage package, CancellationToken cancellationToken = default) =>
        ApplyAsync(productId, product =>
        {
            product.Update(name, price);
            product.ChangePackage(package);
        }, cancellationToken);

    public Task ChangeLookAsync(Guid productId, KitPalette palette, KitKind? kind, CancellationToken cancellationToken = default) =>
        ApplyAsync(productId, product =>
        {
            product.ChangePalette(palette);
            if (kind is { } newKind)
            {
                product.ChangeKitKind(newKind);
            }
        }, cancellationToken);

    public Task ChangeRestockLevelAsync(Guid productId, int? level, CancellationToken cancellationToken = default) =>
        ApplyAsync(productId, product => product.ChangeRestockLevel(level), cancellationToken);

    public Task ActivateAsync(Guid productId, CancellationToken cancellationToken = default) =>
        ApplyAsync(productId, product => product.Activate(), cancellationToken);

    public Task DeactivateAsync(Guid productId, CancellationToken cancellationToken = default) =>
        ApplyAsync(productId, product => product.Deactivate(), cancellationToken);

    public async Task<StockAdjustmentResult> AdjustStockAsync(Guid productId, int delta, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(delta);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var adjusted = await db.Products
            .Where(p => p.Id == productId && p.Stock + delta >= 0)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Stock, p => p.Stock + delta), cancellationToken);

        if (adjusted == 1)
        {
            db.RecordStockMovement(productId, delta, StockMovementReason.Adjusted, clock.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return StockAdjustmentResult.Adjusted;
        }

        if (!await db.Products.AnyAsync(p => p.Id == productId, cancellationToken))
        {
            throw new ProductNotFoundException(productId);
        }

        return StockAdjustmentResult.WouldGoNegative;
    }

    public async Task<StockStatement> GetStockStatementAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        var product = await db.Products
            .AsNoTracking()
            .Where(p => p.Id == productId)
            .Select(p => new { p.Name, p.Stock })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new ProductNotFoundException(productId);

        var movements = db.StockMovements.AsNoTracking().Where(m => m.ProductId == productId);
        var total = await movements.SumAsync(m => m.Quantity, cancellationToken);
        var count = await movements.CountAsync(cancellationToken);
        var latest = await movements
            .OrderByDescending(m => m.OccurredAt)
            .ThenByDescending(m => m.Quantity)
            .Take(StockStatement.MaxShown)
            .Select(m => new StockMovementView(m.OccurredAt, m.Quantity, m.Reason, m.OrderId))
            .ToListAsync(cancellationToken);

        return new StockStatement(productId, product.Name, product.Stock, total, count, latest);
    }

    private void RecordCreation(Product product)
    {
        if (product.Stock > 0)
        {
            db.RecordStockMovement(product.Id, product.Stock, StockMovementReason.Created, clock.GetUtcNow());
        }
    }

    private async Task ApplyAsync(Guid productId, Action<Product> change, CancellationToken cancellationToken)
    {
        var product = await db.Products.SingleOrDefaultAsync(p => p.Id == productId, cancellationToken)
            ?? throw new ProductNotFoundException(productId);

        change.Invoke(product);

        await db.SaveChangesAsync(cancellationToken);
    }
}
