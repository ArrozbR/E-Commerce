using KeycapStore.Application.Notifications;
using KeycapStore.Application.Orders;
using KeycapStore.Domain.Carts;
using KeycapStore.Domain.Catalog;
using KeycapStore.Domain.Orders;
using KeycapStore.Infrastructure.Notifications;
using KeycapStore.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

namespace KeycapStore.Infrastructure.Orders;

internal sealed class ShippingService(AppDbContext db, TimeProvider clock) : IShippingService
{
    public async Task StartPickingAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var order = await db.Orders.SingleOrDefaultAsync(o => o.Id == orderId, cancellationToken)
            ?? throw new OrderNotFoundException(orderId);

        var batchNotConfirmed = order.PreOrderShipsAt is not null && await db.PreOrderOutcomeAsync(order, cancellationToken) is not PreOrderOutcome.Confirmed;
        if (batchNotConfirmed)
        {
            throw new InvalidOrderTransitionException(order.Status, OrderStatus.Picking);
        }

        order.StartPicking();

        await db.SaveChangesAsync(cancellationToken);
    }

    public Task ShipAsync(Guid orderId, string trackingCode, CancellationToken cancellationToken = default) =>
        ApplyAsync(orderId, order =>
        {
            order.MarkShipped(trackingCode);
            db.QueueEmail(EmailKind.OrderShipped, order.Id, clock.GetUtcNow());
        }, cancellationToken);

    public Task DeliverAsync(Guid orderId, CancellationToken cancellationToken = default) =>
        ApplyAsync(orderId, order => order.MarkDelivered(clock.GetUtcNow()), cancellationToken);

    private async Task ApplyAsync(Guid orderId, Action<Order> transition, CancellationToken cancellationToken)
    {
        var order = await db.Orders.SingleOrDefaultAsync(o => o.Id == orderId, cancellationToken)
            ?? throw new OrderNotFoundException(orderId);

        transition.Invoke(order);

        await db.SaveChangesAsync(cancellationToken);
    }
    public async Task ConfirmReturnAsync(Guid orderId, bool restock, CancellationToken cancellationToken = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var order = await db.Orders.SingleOrDefaultAsync(o => o.Id == orderId, cancellationToken)
            ?? throw new OrderNotFoundException(orderId);

        order.ConfirmReturn();

        if (restock)
        {
            await db.ReleaseStockAsync(order, clock.GetUtcNow(), cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);
    }
}
