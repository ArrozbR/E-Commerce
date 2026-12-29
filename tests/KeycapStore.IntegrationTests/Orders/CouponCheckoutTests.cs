using System.Net;
using System.Text;

using KeycapStore.Application.Carts;
using KeycapStore.Application.Orders;
using KeycapStore.Domain.Catalog;
using KeycapStore.Domain.Orders;
using KeycapStore.Infrastructure.Persistence;
using KeycapStore.IntegrationTests.Fixtures;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace KeycapStore.IntegrationTests.Orders;

public class CouponCheckoutTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly ShippingAddress Curitiba =
        new("Bruno Lima", "Rua XV de Novembro", "200", null, "Centro", "Curitiba", "PR", "80020310");

    private static async Task<Guid> CartWithAKitAsync(WebApplicationFactory<Program> factory, string customerId, int quantity = 2)
    {
        var product = new Product($"Kit Cupom {customerId}", 100m, 10, TestPackage.Standard);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Products.Add(product);
        await db.SaveChangesAsync();
        await scope.ServiceProvider.GetRequiredService<ICartService>().AddItemAsync(customerId, product.Id, quantity);
        return product.Id;
    }

    private static async Task<PlaceOrderResult> PlaceOrderAsync(WebApplicationFactory<Program> factory, string customerId, string? coupon)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ICheckoutService>()
            .PlaceOrderAsync(customerId, Curitiba, TestShipping.PacServiceId, couponCode: coupon);
    }

    private static async Task<CouponCheck> CheckAsync(WebApplicationFactory<Program> factory, string customerId, string? coupon)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ICheckoutService>().CheckCouponAsync(customerId, coupon);
    }

    private static async Task<Order> OrderAsync(WebApplicationFactory<Program> factory, Guid orderId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Orders.AsNoTracking().SingleAsync(o => o.Id == orderId);
    }

    private static async Task SetStatusAsync(WebApplicationFactory<Program> factory, Guid orderId, OrderStatus status)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Orders.Where(o => o.Id == orderId)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, status));
    }

    private static async Task<Guid> FirstOrderAsync(WebApplicationFactory<Program> factory, string customerId, OrderStatus status)
    {
        await CartWithAKitAsync(factory, customerId, 1);
        var first = await PlaceOrderAsync(factory, customerId, null);
        Assert.True(first.Succeeded);
        await SetStatusAsync(factory, first.OrderId!.Value, status);
        return first.OrderId.Value;
    }

    private static async Task<HttpResponseMessage> SendWebhookAsync(WebApplicationFactory<Program> factory, string payload)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/stripe")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Stripe-Signature", StripeWebhookSigner.Sign(payload));

        return await factory.CreateClient().SendAsync(request);
    }

    [Fact]
    public async Task PlaceOrder_WithPrimeira10_Takes10PercentOffTheItems_AndKeepsTheShippingWhole()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        await CartWithAKitAsync(factory, "cupom-primeira");

        var result = await PlaceOrderAsync(factory, "cupom-primeira", "  primeira10 ");

        Assert.True(result.Succeeded);
        var order = await OrderAsync(factory, result.OrderId!.Value);
        Assert.Equal("PRIMEIRA10", order.CouponCode);
        Assert.Equal(10.00m, Assert.Single(order.Items).UnitDiscount);
        Assert.Equal(200.00m, order.Subtotal);
        Assert.Equal(20.00m, order.Discount);
        Assert.Equal(15.00m, order.ShippingFee);
        Assert.Equal(195.00m, order.Total);
    }

    [Fact]
    public async Task PlaceOrder_WithoutCoupon_HasNoDiscount()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        await CartWithAKitAsync(factory, "cupom-sem");

        var result = await PlaceOrderAsync(factory, "cupom-sem", "   ");

        var order = await OrderAsync(factory, result.OrderId!.Value);
        Assert.Null(order.CouponCode);
        Assert.Equal(0m, order.Discount);
        Assert.Equal(215.00m, order.Total);
    }

    [Fact]
    public async Task PlaceOrder_WithAnUnknownCode_IsRefused_AndReservesNothing()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var kit = await CartWithAKitAsync(factory, "cupom-falso");

        var result = await PlaceOrderAsync(factory, "cupom-falso", "PRIMEIRA20");

        Assert.Equal(PlaceOrderFailure.CouponInvalid, result.Failure);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(10, await db.Products.Where(p => p.Id == kit).Select(p => p.Stock).SingleAsync());
        Assert.False(await db.Orders.AnyAsync(o => o.CustomerId == "cupom-falso"));
        Assert.True(await db.Carts.AnyAsync(c => c.CustomerId == "cupom-falso"));
    }

    [Theory]
    [InlineData(OrderStatus.Paid)]
    [InlineData(OrderStatus.Delivered)]
    [InlineData(OrderStatus.Cancelled)]
    [InlineData(OrderStatus.Refunded)]
    [InlineData(OrderStatus.PaidOutOfStock)]
    public async Task PlaceOrder_WithTheCoupon_AfterAnOrderThatWasPaid_IsRefused_ButWithoutItWorks(OrderStatus status)
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var customer = $"cupom-ja-comprou-{status}";
        await FirstOrderAsync(factory, customer, status);
        await CartWithAKitAsync(factory, customer);

        var withCoupon = await PlaceOrderAsync(factory, customer, "PRIMEIRA10");
        var withoutCoupon = await PlaceOrderAsync(factory, customer, null);

        Assert.Equal(PlaceOrderFailure.CouponFirstPurchaseOnly, withCoupon.Failure);
        Assert.True(withoutCoupon.Succeeded);
    }

    [Theory]
    [InlineData(OrderStatus.Expired)]
    [InlineData(OrderStatus.Failed)]
    public async Task PlaceOrder_WithTheCoupon_AfterAnOrderThatWasNeverPaid_Works(OrderStatus status)
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var customer = $"cupom-nunca-pagou-{status}";
        await FirstOrderAsync(factory, customer, status);
        await CartWithAKitAsync(factory, customer);

        var result = await PlaceOrderAsync(factory, customer, "PRIMEIRA10");

        Assert.True(result.Succeeded);
        Assert.Equal(20.00m, (await OrderAsync(factory, result.OrderId!.Value)).Discount);
    }

    [Fact]
    public async Task CheckCoupon_LooksOnlyAtTheOrdersOfThatCustomer()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        await FirstOrderAsync(factory, "cupom-outro-cliente", OrderStatus.Paid);

        Assert.Same(Coupon.FirstPurchase, (await CheckAsync(factory, "cupom-cliente-novo", "primeira10")).Coupon);
        Assert.Equal(PlaceOrderFailure.CouponFirstPurchaseOnly, (await CheckAsync(factory, "cupom-outro-cliente", "primeira10")).Failure);
        Assert.Equal(CouponCheck.None, await CheckAsync(factory, "cupom-cliente-novo", null));
        Assert.Equal(PlaceOrderFailure.CouponInvalid, (await CheckAsync(factory, "cupom-cliente-novo", "DESCONTO")).Failure);
    }

    [Fact]
    public async Task Webhook_PaymentOfTheDiscountedTotal_ConfirmsTheOrder_ButTheFullPriceDoesNot()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        await CartWithAKitAsync(factory, "cupom-webhook-certo");
        var discounted = (await PlaceOrderAsync(factory, "cupom-webhook-certo", "PRIMEIRA10")).OrderId!.Value;
        await CartWithAKitAsync(factory, "cupom-webhook-cheio");
        var fullPrice = (await PlaceOrderAsync(factory, "cupom-webhook-cheio", "PRIMEIRA10")).OrderId!.Value;

        var paid = await SendWebhookAsync(factory, StripeWebhookSigner.CheckoutCompleted("evt_test_cupom_certo", discounted, 19500));
        var divergent = await SendWebhookAsync(factory, StripeWebhookSigner.CheckoutCompleted("evt_test_cupom_cheio", fullPrice, 21500));

        Assert.Equal(HttpStatusCode.OK, paid.StatusCode);
        Assert.Equal(HttpStatusCode.OK, divergent.StatusCode);
        Assert.Equal(OrderStatus.Paid, (await OrderAsync(factory, discounted)).Status);
        Assert.Equal(OrderStatus.AwaitingPayment, (await OrderAsync(factory, fullPrice)).Status);
    }
}
