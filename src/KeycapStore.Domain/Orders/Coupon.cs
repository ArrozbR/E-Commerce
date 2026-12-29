namespace KeycapStore.Domain.Orders;

public sealed class Coupon
{
    public const int MaxCodeLength = 30;

    public static readonly Coupon FirstPurchase = new("PRIMEIRA10", 10);

    public Coupon(string code, int percentOff)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(code.Trim().Length, MaxCodeLength, nameof(code));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(percentOff);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(percentOff, 100);

        Code = Normalize(code);
        PercentOff = percentOff;
    }

    public string Code { get; }

    public int PercentOff { get; }

    public static Coupon? Find(string? code) =>
        !string.IsNullOrWhiteSpace(code) && Normalize(code) == FirstPurchase.Code ? FirstPurchase : null;

    public decimal UnitDiscount(decimal unitPrice) =>
        decimal.Round(unitPrice * PercentOff / 100m, 2, MidpointRounding.AwayFromZero);

    private static string Normalize(string code) => code.Trim().ToUpperInvariant();
}
