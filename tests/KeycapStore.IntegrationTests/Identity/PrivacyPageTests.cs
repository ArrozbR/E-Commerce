using System.Net;

using KeycapStore.IntegrationTests.Fixtures;

namespace KeycapStore.IntegrationTests.Identity;

public class PrivacyPageTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string PrivacyPath = "/Home/Privacy";

    [Fact]
    public async Task Privacy_InPortuguese_ExplainsTheDemoStore_TheDataKept_AndHowToDeleteIt()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var client = PageClient.Anonymous(factory);

        var response = await client.GetAsync(PrivacyPath);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("<h1>Privacidade</h1>", html);
        Assert.Contains("A KeycapStore é uma loja de demonstração", html);
        Assert.Contains("Não use dados reais de cartão.", html);
        Assert.Contains("Os dados do cartão e do Pix nunca passam pela loja", html);
        Assert.Contains("Não há anúncios nem cookies de análise ou de rastreamento.", html);
        Assert.Contains("href=\"/Account\"", html);
        Assert.Contains("href=\"https://github.com/ArrozbR/E-Commerce\"", html);
        Assert.DoesNotContain("Use this page to detail", html);
    }

    [Fact]
    public async Task Privacy_InEnglish_IsWrittenInEnglish()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var client = PageClient.Anonymous(factory);
        var token = PageClient.TokenFrom(await client.GetStringAsync("/"));
        await client.PostAsync("/Language/Set", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["culture"] = "en-US",
            ["returnUrl"] = PrivacyPath,
            ["__RequestVerificationToken"] = token,
        }));

        var html = WebUtility.HtmlDecode(await client.GetStringAsync(PrivacyPath));

        Assert.Contains("<h1>Privacy</h1>", html);
        Assert.Contains("KeycapStore is a demo store, built as a portfolio project.", html);
        Assert.Contains("Do not use real card details.", html);
        Assert.Contains("There are no ads and no analytics or tracking cookies.", html);
        Assert.Contains("Last updated on December 29, 2026.", html);
        Assert.DoesNotContain("loja de demonstração", html);
    }

    [Fact]
    public async Task EveryPage_LinksToThePrivacyPage_InTheFooter()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();

        var html = await PageClient.Anonymous(factory).GetStringAsync("/Catalog");

        Assert.Contains($"href=\"{PrivacyPath}\"", html);
    }
}
