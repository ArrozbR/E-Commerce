namespace KeycapStore.Domain.Orders;

public sealed class OrderItem
{
    public Guid ProductId { get; private set; }
    public string ProductName { get; private set; }
    public decimal UnitPrice { get; private set; }
    public int Quantity { get; private set; }
    public decimal UnitDiscount { get; private set; }
    public decimal LineTotal => UnitPrice * Quantity;
    public decimal LineDiscount => UnitDiscount * Quantity;
    public decimal UnitPriceToPay => UnitPrice - UnitDiscount;

    public OrderItem(Guid productId, string productName, decimal unitPrice, int quantity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(productName);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(unitPrice);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);

        ProductId = productId;
        ProductName = productName;
        UnitPrice = unitPrice;
        Quantity = quantity;
    }

    internal void ApplyDiscount(decimal unitDiscount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(unitDiscount);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(unitDiscount, UnitPrice);

        UnitDiscount = unitDiscount;
    }
}
