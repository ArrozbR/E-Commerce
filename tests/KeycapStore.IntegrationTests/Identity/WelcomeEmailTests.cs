using System.Net;

using KeycapStore.Application.Identity;
using KeycapStore.Application.Notifications;
using KeycapStore.Infrastructure.Persistence;
using KeycapStore.IntegrationTests.Fixtures;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using static KeycapStore.IntegrationTests.Fixtures.TestEmails;

namespace KeycapStore.IntegrationTests.Identity;

public class WelcomeEmailTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static async Task<AccountResult> RegisterAsync(WebApplicationFactory<Program> factory, string email, string language = "pt-BR")
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IAccountService>().RegisterAsync(email, PageClient.Password, language);
    }

    private static async Task<List<string?>> WelcomeLanguagesAsync(WebApplicationFactory<Program> factory, string email)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var customerId = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
        return await db.OutboxEmails
            .Where(e => e.CustomerId == customerId && e.Kind == EmailKind.Welcome)
            .Select(e => e.Language)
            .ToListAsync();
    }

    private static async Task<int> AllWelcomesAsync(WebApplicationFactory<Program> factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().OutboxEmails.CountAsync(e => e.Kind == EmailKind.Welcome);
    }

    private static async Task<HttpResponseMessage> SignInWithGoogleAsync(HttpClient client)
    {
        var toGoogle = await client.PostAsync("/Account/ExternalLogin", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = PageClient.TokenFrom(await client.GetStringAsync("/Account/Login")),
        }));
        Assert.Equal(HttpStatusCode.Redirect, toGoogle.StatusCode);

        return await client.GetAsync(toGoogle.Headers.Location);
    }

    private static string Plain(string text) => text.Replace('\u00A0', ' ').Replace('\u202F', ' ');

    [Fact]
    public async Task Register_QueuesOneWelcomeEmail_InTheLanguageOfTheSignup()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();

        var result = await RegisterAsync(factory, "boas-vindas-servico@example.com", "en-US");

        Assert.True(result.Succeeded);
        Assert.Equal(["en-US"], await WelcomeLanguagesAsync(factory, "boas-vindas-servico@example.com"));
    }

    [Fact]
    public async Task Register_WithAnEmailAlreadyTaken_QueuesNoOtherWelcome()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        await RegisterAsync(factory, "boas-vindas-repetido@example.com");
        var before = await AllWelcomesAsync(factory);

        var again = await RegisterAsync(factory, "boas-vindas-repetido@example.com");

        Assert.False(again.Succeeded);
        Assert.Equal(before, await AllWelcomesAsync(factory));
    }

    [Fact]
    public async Task RegisterPage_InEnglish_QueuesTheWelcomeInEnglish()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var client = PageClient.Anonymous(factory);
        client.DefaultRequestHeaders.Add("Cookie", ".AspNetCore.Culture=c%3Den-US%7Cuic%3Den-US");

        var response = await client.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = "boas-vindas-pagina@example.com",
            ["Password"] = PageClient.Password,
            ["ConfirmPassword"] = PageClient.Password,
            ["__RequestVerificationToken"] = PageClient.TokenFrom(await client.GetStringAsync("/Account/Register")),
        }));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(["en-US"], await WelcomeLanguagesAsync(factory, "boas-vindas-pagina@example.com"));
    }

    [Fact]
    public async Task Google_FirstTime_QueuesOneWelcome_AndTheNextSignInsQueueNoOther()
    {
        var google = new FakeGoogleAccount { Id = "google-boas-vindas", Email = "boas-vindas@gmail.com" };
        await using var factory = await postgres.CreateMigratedFactoryAsync(google);

        var first = await SignInWithGoogleAsync(PageClient.Anonymous(factory));
        var second = await SignInWithGoogleAsync(PageClient.Anonymous(factory));

        Assert.Equal("/Catalog", first.Headers.Location?.OriginalString);
        Assert.Equal("/Catalog", second.Headers.Location?.OriginalString);
        Assert.Equal(["pt-BR"], await WelcomeLanguagesAsync(factory, "boas-vindas@gmail.com"));
    }

    [Fact]
    public async Task Google_WithTheEmailOfAnAccountWithPassword_IsRefused_AndQueuesNoWelcome()
    {
        var google = new FakeGoogleAccount { Id = "google-ja-cadastrado", Email = "boas-vindas-senha@example.com" };
        await using var factory = await postgres.CreateMigratedFactoryAsync(google);
        await RegisterAsync(factory, "boas-vindas-senha@example.com");
        var before = await AllWelcomesAsync(factory);

        var response = await SignInWithGoogleAsync(PageClient.Anonymous(factory));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(before, await AllWelcomesAsync(factory));
    }

    [Fact]
    public async Task Welcome_InPortuguese_HasTheCoupon_AndALinkToTheCatalog()
    {
        var sender = new FakeEmailSender();
        await using var factory = await postgres.CreateMigratedFactoryAsync(sender);
        await RegisterAsync(factory, "boas-vindas-texto@example.com");

        await DispatchAsync(factory);

        var message = Assert.Single(sender.Sent, m => m.To == "boas-vindas-texto@example.com");
        Assert.Equal("Boas-vindas à KeycapStore: 10% na primeira compra", message.Subject);
        var text = Plain(message.TextBody);
        Assert.Contains("Sua conta na KeycapStore foi criada.", text);
        Assert.Contains("Cupom de primeira compra: PRIMEIRA10", text);
        Assert.Contains("10% de desconto nos kits. O frete não tem desconto.", text);
        Assert.Contains("https://localhost:7290/Catalog", text);
        Assert.Contains("PRIMEIRA10", message.HtmlBody);
        Assert.Contains("href=\"https://localhost:7290/Catalog\"", message.HtmlBody);
    }

    [Fact]
    public async Task Welcome_InEnglish_IsWrittenInEnglish()
    {
        var sender = new FakeEmailSender();
        await using var factory = await postgres.CreateMigratedFactoryAsync(sender);
        await RegisterAsync(factory, "boas-vindas-ingles@example.com", "en-US");

        await DispatchAsync(factory);

        var message = Assert.Single(sender.Sent, m => m.To == "boas-vindas-ingles@example.com");
        Assert.Equal("Welcome to KeycapStore: 10% off your first purchase", message.Subject);
        Assert.Contains("First-purchase coupon: PRIMEIRA10", Plain(message.TextBody));
        Assert.Contains("Browse the catalog", message.HtmlBody);
    }
}
