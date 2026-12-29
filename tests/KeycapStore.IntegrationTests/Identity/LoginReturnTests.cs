using System.Net;

using KeycapStore.Application.Identity;
using KeycapStore.IntegrationTests.Fixtures;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace KeycapStore.IntegrationTests.Identity;

public class LoginReturnTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string KitPage = "/Catalog/6f1c2a7e-3b4d-4c8a-9e21-0a1b2c3d4e01/kit-aurora-base";

    private static async Task RegisterAsync(WebApplicationFactory<Program> factory, string email)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<IAccountService>().RegisterAsync(email, PageClient.Password);
        Assert.True(result.Succeeded, string.Join("; ", result.Errors));
    }

    private static async Task<HttpResponseMessage> PostLoginAsync(HttpClient client, string email, string returnUrl)
    {
        var token = PageClient.TokenFrom(await client.GetStringAsync("/Account/Login"));

        return await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = email,
            ["Password"] = PageClient.Password,
            ["ReturnUrl"] = returnUrl,
            ["__RequestVerificationToken"] = token,
        }));
    }

    private static async Task<HttpResponseMessage> AddToCartFromAsync(HttpClient client, string? referer)
    {
        var token = PageClient.TokenFrom(await client.GetStringAsync("/Catalog"));
        using var request = new HttpRequestMessage(HttpMethod.Post, "/Cart/Add")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["productId"] = "6f1c2a7e-3b4d-4c8a-9e21-0a1b2c3d4e01",
                ["__RequestVerificationToken"] = token,
            }),
        };
        if (referer is not null)
        {
            request.Headers.Referrer = new Uri(referer);
        }

        return await client.SendAsync(request);
    }

    [Fact]
    public async Task Login_AfterTryingToOpenAPage_GoesBackToThatPage()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        await RegisterAsync(factory, "volta-carrinho@test.com");
        var client = PageClient.Anonymous(factory);

        var toLogin = await client.GetAsync("/Cart");
        var loginPage = await client.GetStringAsync(toLogin.Headers.Location);
        var response = await PostLoginAsync(client, "volta-carrinho@test.com", "/Cart");

        Assert.EndsWith("/Account/Login?ReturnUrl=%2FCart", toLogin.Headers.Location?.OriginalString);
        Assert.Contains("name=\"ReturnUrl\" value=\"/Cart\"", loginPage);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Cart", response.Headers.Location?.OriginalString);
    }

    [Theory]
    [InlineData("https://golpe.example/entrar")]
    [InlineData("//golpe.example/entrar")]
    [InlineData("/\\golpe.example/entrar")]
    public async Task Login_WithAReturnUrlToAnotherSite_GoesToTheCatalog(string returnUrl)
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var email = $"golpe-{Guid.NewGuid():N}@test.com";
        await RegisterAsync(factory, email);

        var response = await PostLoginAsync(PageClient.Anonymous(factory), email, returnUrl);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Catalog", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task AddToCart_WithoutLogin_GoesToLogin_AndThenBackToThePageOfTheKit()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();

        var response = await AddToCartFromAsync(PageClient.Anonymous(factory), "https://localhost" + KitPage);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Account/Login?ReturnUrl=" + Uri.EscapeDataString(KitPage), response.Headers.Location?.OriginalString);
    }

    [Theory]
    [InlineData("https://golpe.example" + KitPage)]
    [InlineData(null)]
    public async Task AddToCart_WithoutLogin_FromAnotherSiteOrWithoutReferer_GoesToLoginWithoutReturnUrl(string? referer)
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();

        var response = await AddToCartFromAsync(PageClient.Anonymous(factory), referer);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Account/Login", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Google_AfterTryingToOpenAPage_GoesBackToThatPage()
    {
        var google = new FakeGoogleAccount { Id = "google-volta-carrinho", Email = "volta-google@gmail.com" };
        await using var factory = await postgres.CreateMigratedFactoryAsync(google);
        var client = PageClient.Anonymous(factory);
        var loginPage = await client.GetStringAsync("/Account/Login?ReturnUrl=%2FCart");

        var toGoogle = await client.PostAsync("/Account/ExternalLogin", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["returnUrl"] = "/Cart",
            ["__RequestVerificationToken"] = PageClient.TokenFrom(loginPage),
        }));
        var response = await client.GetAsync(toGoogle.Headers.Location);

        Assert.Contains("name=\"returnUrl\" value=\"/Cart\"", loginPage);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Cart", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Google_WithAReturnUrlToAnotherSite_GoesToTheCatalog()
    {
        var google = new FakeGoogleAccount { Id = "google-golpe-volta", Email = "golpe-google@gmail.com" };
        await using var factory = await postgres.CreateMigratedFactoryAsync(google);
        var client = PageClient.Anonymous(factory);
        var token = PageClient.TokenFrom(await client.GetStringAsync("/Account/Login"));

        var toGoogle = await client.PostAsync("/Account/ExternalLogin", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["returnUrl"] = "https://golpe.example/entrar",
            ["__RequestVerificationToken"] = token,
        }));
        var response = await client.GetAsync(toGoogle.Headers.Location);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Catalog", response.Headers.Location?.OriginalString);
    }
}
