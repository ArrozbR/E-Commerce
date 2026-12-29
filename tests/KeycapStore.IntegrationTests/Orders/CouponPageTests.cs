using System.Net;
using System.Text.RegularExpressions;

using KeycapStore.Application.Identity;
using KeycapStore.Domain.Catalog;
using KeycapStore.Domain.Orders;
using KeycapStore.Infrastructure.Identity;
using KeycapStore.Infrastructure.Persistence;
using KeycapStore.IntegrationTests.Fixtures;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace KeycapStore.IntegrationTests.Orders;

public class CouponPageTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static string Plain(string html) => WebUtility.HtmlDecode(html).Replace('\u00A0', ' ').Replace('\u202F', ' ');

    private static async Task<string> HtmlOfAsync(HttpResponseMessage response) => Plain(await response.Content.ReadAsStringAsync());

    private static async Task AddNewKitAsync(WebApplicationFactory<Program> factory, HttpClient client, string name)
    {
        var product = new Product(name, 349.90m, 20, TestPackage.Standard);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Products.Add(product);
            await db.SaveChangesAsync();
        }

        var add = await client.PostAsync("/Cart/Add", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["productId"] = product.Id.ToString(),
            ["__RequestVerificationToken"] = PageClient.TokenFrom(await client.GetStringAsync("/Catalog")),
        }));
        Assert.Equal(HttpStatusCode.Redirect, add.StatusCode);
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string url, string? coupon, string? shippingServiceId = null)
    {
        var form = new Dictionary<string, string>
        {
            ["RecipientName"] = "Bruno Lima",
            ["PostalCode"] = "80020-310",
            ["Street"] = "Rua XV de Novembro",
            ["Number"] = "200",
            ["District"] = "Centro",
            ["City"] = "Curitiba",
            ["State"] = "PR",
            ["__RequestVerificationToken"] = PageClient.TokenFrom(await client.GetStringAsync("/Checkout")),
        };
        if (coupon is not null)
        {
            form["CouponCode"] = coupon;
        }

        if (shippingServiceId is not null)
        {
            form["ShippingServiceId"] = shippingServiceId;
        }

        return await client.PostAsync(url, new FormUrlEncodedContent(form));
    }

    private static Guid OrderIdFrom(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return Guid.Parse(Regex.Match(response.Headers.Location!.OriginalString, "^/Checkout/Pay/(.+)$").Groups[1].Value);
    }

    private static async Task MarkPaidAsync(WebApplicationFactory<Program> factory, Guid orderId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Orders.Where(o => o.Id == orderId)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, OrderStatus.Paid));
    }

    private static async Task<int> OrdersOfAsync(WebApplicationFactory<Program> factory, string email)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var customerId = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
        return await db.Orders.CountAsync(o => o.CustomerId == customerId);
    }

    [Fact]
    public async Task ShippingStep_WithTheCoupon_ShowsTheDiscount_AndTakesItOffEveryTotal()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var client = await PageClient.LoggedInAsync(factory, "cupom-resumo@example.com");
        await AddNewKitAsync(factory, client, "Kit Cupom Resumo");

        var html = await HtmlOfAsync(await PostAsync(client, "/Checkout/Shipping", " primeira10 "));

        Assert.Contains("Cupom aplicado: 10% de desconto nos itens.", html);
        Assert.Matches(@"data-summary-discount>\s*<dt>Cupom PRIMEIRA10</dt>\s*<dd>−R\$ 34,99</dd>", html);
        Assert.Contains("data-shipping=\"R$ 15,00\" data-total=\"R$ 329,91\"", html);
        Assert.Contains("data-shipping=\"R$ 45,00\" data-total=\"R$ 359,91\"", html);
        Assert.Contains("<span data-summary-total>R$ 314,91</span>", html);
    }

    [Fact]
    public async Task ShippingStep_WithAnUnknownCoupon_ShowsTheErrorNextToTheField_AndStillListsTheOptions()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var client = await PageClient.LoggedInAsync(factory, "cupom-desconhecido@example.com");
        await AddNewKitAsync(factory, client, "Kit Cupom Desconhecido");

        var html = await HtmlOfAsync(await PostAsync(client, "/Checkout/Shipping", "DESCONTO50"));

        Assert.Matches(@"data-coupon-field>[\s\S]*?Cupom inválido\.[\s\S]*?</div>", html);
        Assert.Contains("Continuar para o pagamento", html);
        Assert.DoesNotContain("data-summary-discount", html);
        Assert.Contains("data-shipping=\"R$ 15,00\" data-total=\"R$ 364,90\"", html);
    }

    [Fact]
    public async Task PlaceOrder_WithTheCoupon_ShowsTheDiscountOnThePaymentAndOrderPages()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var client = await PageClient.LoggedInAsync(factory, "cupom-pedido@example.com");
        await AddNewKitAsync(factory, client, "Kit Cupom Pedido");

        var orderId = OrderIdFrom(await PostAsync(client, "/Checkout", "PRIMEIRA10", "1"));

        var pay = Plain(await client.GetStringAsync($"/Checkout/Pay/{orderId}"));
        Assert.Matches(@"data-summary-discount>\s*<dt>Cupom PRIMEIRA10</dt>\s*<dd>−R\$ 34,99</dd>", pay);
        Assert.Contains("R$ 329,91", pay);
        var details = Plain(await client.GetStringAsync($"/Orders/Details/{orderId}"));
        Assert.Matches(@"data-summary-discount>\s*<dt>Cupom PRIMEIRA10</dt>\s*<dd>−R\$ 34,99</dd>", details);
        Assert.Contains("R$ 329,91", details);
    }

    [Fact]
    public async Task PlaceOrder_WithTheCoupon_AfterAPaidOrder_ShowsTheError_AndCreatesNoOrder()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var client = await PageClient.LoggedInAsync(factory, "cupom-segunda-compra@example.com");
        await AddNewKitAsync(factory, client, "Kit Cupom Primeira Compra");
        await MarkPaidAsync(factory, OrderIdFrom(await PostAsync(client, "/Checkout", null, "1")));
        await AddNewKitAsync(factory, client, "Kit Cupom Segunda Compra");

        var response = await PostAsync(client, "/Checkout", "PRIMEIRA10", "1");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await HtmlOfAsync(response);
        Assert.Matches(@"data-coupon-field>[\s\S]*?Este cupom é só para a primeira compra\.[\s\S]*?</div>", html);
        Assert.Contains("Continuar para o pagamento", html);
        Assert.Equal(1, await OrdersOfAsync(factory, "cupom-segunda-compra@example.com"));
    }

    [Fact]
    public async Task ShippingStep_InEnglish_TranslatesTheCouponTexts()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var client = await PageClient.LoggedInAsync(factory, "cupom-ingles@example.com");
        var language = await client.PostAsync("/Language/Set", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["culture"] = "en-US",
            ["returnUrl"] = "/Catalog",
            ["__RequestVerificationToken"] = PageClient.TokenFrom(await client.GetStringAsync("/Catalog")),
        }));
        Assert.Equal(HttpStatusCode.Redirect, language.StatusCode);
        await AddNewKitAsync(factory, client, "Kit Cupom Ingles");

        var applied = await HtmlOfAsync(await PostAsync(client, "/Checkout/Shipping", "primeira10"));
        var refused = await HtmlOfAsync(await PostAsync(client, "/Checkout/Shipping", "DESCONTO50"));

        Assert.Contains("Discount coupon (optional)", applied);
        Assert.Contains("Coupon applied: 10% off the items.", applied);
        Assert.Matches(@"<dt>Coupon PRIMEIRA10</dt>\s*<dd>−R\$34.99</dd>", applied);
        Assert.Contains("Invalid coupon.", refused);
    }

    [Fact]
    public async Task AdminOrders_ShowTheCouponOfAPaidOrder_NextToTheTotal()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var customer = await PageClient.LoggedInAsync(factory, "cupom-admin-cliente@example.com");
        await AddNewKitAsync(factory, customer, "Kit Cupom Admin");
        await MarkPaidAsync(factory, OrderIdFrom(await PostAsync(customer, "/Checkout", "PRIMEIRA10", "1")));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IAccountService>().RegisterAsync("cupom-admin@example.com", PageClient.Password);
        }

        Assert.True((await factory.Services.CreateAdminAsync("cupom-admin@example.com")).Succeeded);
        var admin = await PageClient.LoggedInAsync(factory, "cupom-admin@example.com");

        var html = Plain(await admin.GetStringAsync("/admin/orders"));

        Assert.Matches(@"R\$ 329,91</span>\s*<p[^>]*data-order-discount>Cupom PRIMEIRA10: −R\$ 34,99</p>", html);
    }
}
