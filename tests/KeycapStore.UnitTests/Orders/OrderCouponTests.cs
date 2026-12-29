using KeycapStore.Domain.Orders;

namespace KeycapStore.UnitTests.Orders;

public class OrderCouponTests
{
    private static readonly ShippingAddress SaoPaulo =
        new("Ana Souza", "Avenida Paulista", "1000", null, "Bela Vista", "São Paulo", "SP", "01310100");

    private static Order NewOrder(Coupon? coupon, params OrderItem[] items) =>
        new("customer-1", DateTimeOffset.UnixEpoch, items, SaoPaulo, TestShipping.Pac, coupon: coupon);

    [Fact]
    public void NewOrder_WithoutCoupon_HasNoDiscount()
    {
        var order = NewOrder(null, new OrderItem(Guid.NewGuid(), "Kit A", 329.90m, 1));

        Assert.Null(order.CouponCode);
        Assert.Equal(0m, order.Discount);
        Assert.Equal(0m, Assert.Single(order.Items).UnitDiscount);
        Assert.Equal(344.90m, order.Total);
    }

    [Fact]
    public void NewOrder_WithTheFirstPurchaseCoupon_Takes10PercentOffEachKit_AndNotTheShipping()
    {
        var order = NewOrder(Coupon.FirstPurchase,
            new OrderItem(Guid.NewGuid(), "Kit Brasa (base)", 329.90m, 2),
            new OrderItem(Guid.NewGuid(), "Kit Brasa (teclas de função)", 89.90m, 1));

        Assert.Equal("PRIMEIRA10", order.CouponCode);
        Assert.Equal(749.70m, order.Subtotal);
        Assert.Equal(74.97m, order.Discount);
        Assert.Equal(15.00m, order.ShippingFee);
        Assert.Equal(689.73m, order.Total);

        var kit = order.Items[0];
        Assert.Equal(32.99m, kit.UnitDiscount);
        Assert.Equal(296.91m, kit.UnitPriceToPay);
        Assert.Equal(65.98m, kit.LineDiscount);
        Assert.Equal(659.80m, kit.LineTotal);
        Assert.Equal(80.91m, order.Items[1].UnitPriceToPay);
    }

    [Fact]
    public void NewOrder_WithTheCoupon_RoundsTheDiscountOfEachUnit()
    {
        var order = NewOrder(Coupon.FirstPurchase, new OrderItem(Guid.NewGuid(), "Kit Quebrado", 49.95m, 3));

        Assert.Equal(5.00m, order.Items[0].UnitDiscount);
        Assert.Equal(15.00m, order.Discount);
        Assert.Equal(149.85m - 15.00m + 15.00m, order.Total);
    }
}
