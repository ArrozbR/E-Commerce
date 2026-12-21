using System.Net;
using System.Text.RegularExpressions;

using KeycapStore.Application.Identity;
using KeycapStore.Domain.Catalog;
using KeycapStore.Domain.Orders;
using KeycapStore.Infrastructure.Identity;
using KeycapStore.Infrastructure.Persistence;
using KeycapStore.IntegrationTests.Fixtures;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace KeycapStore.IntegrationTests.Orders;

public class AdminDashboardPageTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static async Task<HttpClient> AdminClientAsync(WebApplicationFactory<Program> factory, string email)
    {
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IAccountService>().RegisterAsync(email, PageClient.Password);
        }

        Assert.True((await factory.Services.CreateAdminAsync(email)).Succeeded);
        return await PageClient.LoggedInAsync(factory, email);
    }

    private static async Task<string> PageAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private static async Task<T> SaveAsync<T>(WebApplicationFactory<Program> factory, T entity)
        where T : class
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Add(entity);
        await db.SaveChangesAsync();
        return entity;
    }

    [Fact]
    public async Task Index_Visitor_IsSentToLogin()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();

        var response = await PageClient.Anonymous(factory).GetAsync("/admin");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Account/Login", response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Index_Customer_GetsForbidden_AndNoDashboardInTheMenu()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var client = await PageClient.LoggedInAsync(factory, "painel-cliente@example.com");

        var response = await client.GetAsync("/admin");
        var menu = await client.GetStringAsync("/Catalog");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.DoesNotContain("href=\"/admin\"", menu);
    }

    [Fact]
    public async Task Index_Admin_SeesEverySection_WithSalesThatStandAnd30DaysSelected()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var client = await AdminClientAsync(factory, "painel-admin@example.com");

        var html = await PageAsync(client, "/admin");

        Assert.Contains("href=\"/admin\"", html);
        Assert.Contains("aria-current=\"page\" data-dashboard-view=\"kept\"", html);
        Assert.Contains("aria-current=\"page\" data-dashboard-period=\"30\"", html);
        Assert.Contains("Últimos 30 dias", html);
        Assert.Contains("Mais vendidos", html);
        Assert.Contains("Fila de envio", html);
        Assert.Contains("Precisa de atenção", html);
        Assert.Contains("Estoque baixo", html);
        Assert.DoesNotContain("data-sales-undone", html);
    }

    [Fact]
    public async Task Index_Layout_CardTitlesHaveNoTopMargin_AndEachColumnStacksItsOwnCards()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var client = await AdminClientAsync(factory, "painel-layout@example.com");

        var html = await PageAsync(client, "/admin");

        var titles = Regex.Matches(html, @"<h2 [^>]*class=""([^""]*)""").Select(m => m.Groups[1].Value.Split(' ')).ToList();
        Assert.Equal(6, titles.Count);
        Assert.All(titles, classes => Assert.True(classes.Contains("mt-0") || classes.Contains("m-0"), string.Join(' ', classes)));

        var order = new[]
        {
            "data-dashboard-row=\"sales\"",
            "data-dashboard-column=\"left\"",
            "id=\"top-title\"",
            "id=\"attention-title\"",
            "data-dashboard-column=\"right\"",
            "id=\"queue-title\"",
            "id=\"stock-title\"",
        }.Select(marker => html.IndexOf(marker, StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(-1, order);
        Assert.Equal(order.Order(), order);
    }

    [Fact]
    public async Task Index_AllPaidAnd7Days_AreSelected_AndTheOtherLinksKeepThem()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var client = await AdminClientAsync(factory, "painel-subabas@example.com");

        var html = await PageAsync(client, "/admin?view=all&period=7");

        Assert.Contains("aria-current=\"page\" data-dashboard-view=\"all\"", html);
        Assert.Contains("aria-current=\"page\" data-dashboard-period=\"7\"", html);
        Assert.Contains("href=\"/admin?view=kept&period=7\"", html);
        Assert.Contains("href=\"/admin?view=all&period=all\"", html);
        Assert.Contains("data-sales-undone=\"today\"", html);
        Assert.Contains("Últimos 7 dias", html);
    }

    [Fact]
    public async Task Index_InvalidValues_FallBackToTheDefaults()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var client = await AdminClientAsync(factory, "painel-invalido@example.com");

        var html = await PageAsync(client, "/admin?view=tudo&period=999");

        Assert.Contains("aria-current=\"page\" data-dashboard-view=\"kept\"", html);
        Assert.Contains("aria-current=\"page\" data-dashboard-period=\"30\"", html);
    }

    [Fact]
    public async Task Index_Admin_SeesALowStockKit_AndAnOrderWaitingForARefund()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var kit = await SaveAsync(factory, new Product("Kit Painel Página", 100m, 0, TestPackage.Standard));
        var order = new Order(
            $"painel-pagina-{Guid.NewGuid():N}",
            DateTimeOffset.UtcNow,
            [new OrderItem(kit.Id, kit.Name, kit.Price, 1)],
            new ShippingAddress("Bruno Lima", "Rua XV de Novembro", "200", null, "Centro", "Curitiba", "PR", "80020310"),
            TestShipping.Pac);
        order.ConfirmPayment();
        order.Cancel();
        await SaveAsync(factory, order);
        var client = await AdminClientAsync(factory, "painel-listas@example.com");

        var html = await PageAsync(client, "/admin");

        Assert.Contains($"data-low-stock=\"{kit.Id}\"", html);
        Assert.Contains($"data-attention=\"{order.Id}\"", html);
        Assert.Contains($"Pedido {order.Id.ToString()[..8]}", html);
    }
}
