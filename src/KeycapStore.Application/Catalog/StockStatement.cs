namespace KeycapStore.Application.Catalog;

public enum StockMovementReason
{
    OpeningBalance,
    Created,
    Reserved,
    Expired,
    Failed,
    Cancelled,
    Returned,
    LateReservation,
    Adjusted,
    Restocked,
}

public sealed record StockMovementView(DateTimeOffset OccurredAt, int Quantity, StockMovementReason Reason, Guid? OrderId);

public sealed record StockStatement(
    Guid ProductId,
    string ProductName,
    int Stock,
    int MovementsTotal,
    int MovementsCount,
    IReadOnlyList<StockMovementView> Movements)
{
    public const int MaxShown = 200;

    public bool Balanced => Stock == MovementsTotal;

    public bool Truncated => MovementsCount > Movements.Count;
}
