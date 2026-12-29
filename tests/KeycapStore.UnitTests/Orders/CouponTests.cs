using KeycapStore.Domain.Orders;

namespace KeycapStore.UnitTests.Orders;

public class CouponTests
{
    [Fact]
    public void FirstPurchase_IsPrimeira10_With10PercentOff()
    {
        Assert.Equal("PRIMEIRA10", Coupon.FirstPurchase.Code);
        Assert.Equal(10, Coupon.FirstPurchase.PercentOff);
    }

    [Theory]
    [InlineData("PRIMEIRA10")]
    [InlineData("primeira10")]
    [InlineData("  Primeira10 ")]
    public void Find_TheFirstPurchaseCode_IgnoresCaseAndSpacesAtTheEnds(string code)
    {
        Assert.Same(Coupon.FirstPurchase, Coupon.Find(code));
    }

    [Theory]
    [InlineData("PRIMEIRA")]
    [InlineData("PRIMEIRA100")]
    [InlineData("PRIMEIRA 10")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Find_AnUnknownOrEmptyCode_IsNull(string? code)
    {
        Assert.Null(Coupon.Find(code));
    }

    [Theory]
    [InlineData(329.90, 32.99)]
    [InlineData(89.90, 8.99)]
    [InlineData(100, 10)]
    [InlineData(49.95, 5.00)]
    [InlineData(0.05, 0.01)]
    public void UnitDiscount_IsTheShareOfThePrice_RoundedToTheCent(decimal price, decimal discount)
    {
        Assert.Equal(discount, Coupon.FirstPurchase.UnitDiscount(price));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(100)]
    public void NewCoupon_WithAPercentOutOfRange_Throws(int percentOff)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Coupon("CUPOM", percentOff));
    }

    [Fact]
    public void NewCoupon_WithACodeTooLong_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Coupon(new string('A', Coupon.MaxCodeLength + 1), 10));
    }
}
