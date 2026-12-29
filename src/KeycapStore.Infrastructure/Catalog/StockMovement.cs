using KeycapStore.Application.Catalog;
using KeycapStore.Domain.Catalog;
using KeycapStore.Domain.Orders;
using KeycapStore.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KeycapStore.Infrastructure.Catalog;

public sealed class StockMovement
{
    public const int MaxReasonLength = 30;

    public StockMovement(Guid productId, DateTimeOffset occurredAt, int quantity, StockMovementReason reason, Guid? orderId = null)
    {
        ArgumentOutOfRangeException.ThrowIfZero(quantity);

        Id = Guid.NewGuid();
        ProductId = productId;
        OccurredAt = occurredAt;
        Quantity = quantity;
        Reason = reason;
        OrderId = orderId;
    }

    public Guid Id { get; private set; }

    public Guid ProductId { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    public int Quantity { get; private set; }

    public StockMovementReason Reason { get; private set; }

    public Guid? OrderId { get; private set; }
}

internal sealed class StockMovementConfiguration : IEntityTypeConfiguration<StockMovement>
{
    public void Configure(EntityTypeBuilder<StockMovement> builder)
    {
        builder.ToTable("stock_movements");
        builder.HasKey(m => m.Id);

        builder.Property(m => m.Reason)
            .HasConversion<string>()
            .HasMaxLength(StockMovement.MaxReasonLength);

        builder.HasIndex(m => new { m.ProductId, m.OccurredAt });
        builder.HasIndex(m => m.OrderId);

        builder.HasOne<Product>()
            .WithMany()
            .HasForeignKey(m => m.ProductId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Order>()
            .WithMany()
            .HasForeignKey(m => m.OrderId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal static class StockMovements
{
    public static void RecordStockMovement(this AppDbContext db, Guid productId, int quantity, StockMovementReason reason, DateTimeOffset now, Guid? orderId = null) =>
        db.StockMovements.Add(new StockMovement(productId, now, quantity, reason, orderId));
}
