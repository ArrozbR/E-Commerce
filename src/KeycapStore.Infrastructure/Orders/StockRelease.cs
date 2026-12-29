using KeycapStore.Application.Catalog;
using KeycapStore.Domain.Orders;
using KeycapStore.Infrastructure.Catalog;
using KeycapStore.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

namespace KeycapStore.Infrastructure.Orders;

internal static class StockRelease
{
    public static async Task ReleaseStockAsync(this AppDbContext db, Order order, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var reason = order.Status switch
        {
            OrderStatus.Expired => StockMovementReason.Expired,
            OrderStatus.Failed => StockMovementReason.Failed,
            OrderStatus.Cancelled => StockMovementReason.Cancelled,
            OrderStatus.Returned => StockMovementReason.Returned,
            _ => throw new InvalidOperationException($"O estoque não volta de um pedido na situação {order.Status}."),
        };

        foreach (var item in order.Items.OrderBy(i => i.ProductId))
        {
            await db.Products
                .Where(p => p.Id == item.ProductId)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Stock, p => p.Stock + item.Quantity), cancellationToken);

            db.RecordStockMovement(item.ProductId, item.Quantity, reason, now, order.Id);
        }
    }

    public static async Task<bool> TryReserveStockAsync(this AppDbContext db, Order order, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var transaction = db.Database.CurrentTransaction
            ?? throw new InvalidOperationException("A reserva de estoque precisa de uma transação aberta.");

        await transaction.CreateSavepointAsync("reserve", cancellationToken);

        foreach (var item in order.Items.OrderBy(i => i.ProductId))
        {
            var reserved = await db.Products
                .Where(p => p.Id == item.ProductId && p.Stock >= item.Quantity && p.IsActive
                    && (p.PreOrderEndsAt == null || p.PreOrderEndsAt > now))
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Stock, p => p.Stock - item.Quantity), cancellationToken);

            if (reserved == 0)
            {
                await transaction.RollbackToSavepointAsync("reserve", cancellationToken);
                return false;
            }
        }

        foreach (var item in order.Items)
        {
            db.RecordStockMovement(item.ProductId, -item.Quantity, StockMovementReason.LateReservation, now, order.Id);
        }

        return true;
    }
}
