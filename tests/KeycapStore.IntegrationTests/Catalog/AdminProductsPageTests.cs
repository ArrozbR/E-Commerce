using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

using KeycapStore.Application.Catalog;
using KeycapStore.Application.Identity;
using KeycapStore.Domain.Catalog;
using KeycapStore.Infrastructure.Identity;
using KeycapStore.Infrastructure.Persistence;
using KeycapStore.IntegrationTests.Fixtures;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace KeycapStore.IntegrationTests.Catalog;

public class AdminProductsPageTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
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

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string url, Dictionary<string, string>? fields = null)
    {
        var form = new Dictionary<string, string>(fields ?? [])
        {
            ["__RequestVerificationToken"] = PageClient.TokenFrom(await client.GetStringAsync("/Catalog")),
        };

        return await client.PostAsync(url, new FormUrlEncodedContent(form));
    }

    private static async Task<Guid> SaveProductAsync(WebApplicationFactory<Program> factory, string name, int stock)
    {
        var product = new Product(name, 100m, stock, TestPackage.Standard);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Products.Add(product);
        await db.SaveChangesAsync();

        return product.Id;
    }

    private static async Task<Product?> ProductAsync(WebApplicationFactory<Program> factory, string name)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Products.AsNoTracking().SingleOrDefaultAsync(p => p.Name == name);
    }

    private static async Task<string> PageAsync(HttpClient client, string url) =>
        WebUtility.HtmlDecode(await client.GetStringAsync(url));

    [Fact]
    public async Task Visitor_IsSentToLogin()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();

        var response = await PageClient.Anonymous(factory).GetAsync("/admin/products");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Account/Login", response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Customer_GetsForbidden_AndCannotChangeTheStock()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var productId = await SaveProductAsync(factory, "Kit Cliente Curioso", stock: 5);
        var customer = await PageClient.LoggedInAsync(factory, "curioso-produtos@example.com");

        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync("/admin/products")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(customer, $"/admin/products/{productId}/adjust-stock", new() { ["delta"] = "100" })).StatusCode);
        Assert.Equal(5, (await ProductAsync(factory, "Kit Cliente Curioso"))!.Stock);
    }

    [Fact]
    public async Task Admin_CreatesAProduct_WithCommaInThePrice_AndItShowsInTheCatalog()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var admin = await AdminClientAsync(factory, "admin-cria@example.com");

        var response = await PostAsync(admin, "/admin/products", new() { ["Name"] = "Kit Criado Pela Página", ["Price"] = "199,90", ["Stock"] = "7", ["Weight"] = "0,8", ["WidthCm"] = "30", ["HeightCm"] = "6", ["LengthCm"] = "20" });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var product = await ProductAsync(factory, "Kit Criado Pela Página");
        Assert.NotNull(product);
        Assert.Equal(199.90m, product.Price);
        Assert.Equal(7, product.Stock);
        Assert.Equal(new ProductPackage(0.8m, 30, 6, 20), product.Package);
        Assert.Contains("Kit Criado Pela Página", await PageAsync(admin, "/Catalog"));
    }

    [Theory]
    [InlineData("199.90")]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("1,999")]
    [InlineData("abc")]
    public async Task Admin_CreateWithAnInvalidPrice_IsRefusedWithAMessage(string price)
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var admin = await AdminClientAsync(factory, $"admin-preco-{Guid.NewGuid():N}@example.com");
        var name = $"Kit Preço Inválido {Guid.NewGuid():N}";

        var response = await PostAsync(admin, "/admin/products", new() { ["Name"] = name, ["Price"] = price, ["Stock"] = "1", ["Weight"] = "0,8", ["WidthCm"] = "30", ["HeightCm"] = "6", ["LengthCm"] = "20" });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Null(await ProductAsync(factory, name));
        Assert.Contains("Preço inválido", await PageAsync(admin, "/admin/products"));
    }

    [Fact]
    public async Task Admin_EditsNameAndPrice()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var productId = await SaveProductAsync(factory, "Kit Antes da Edição", stock: 5);
        var admin = await AdminClientAsync(factory, "admin-edita@example.com");

        await PostAsync(admin, $"/admin/products/{productId}/edit", new() { ["Name"] = "Kit Depois da Edição", ["Price"] = "120,50", ["Weight"] = "1,25", ["WidthCm"] = "40", ["HeightCm"] = "8", ["LengthCm"] = "25" });

        var product = await ProductAsync(factory, "Kit Depois da Edição");
        Assert.NotNull(product);
        Assert.Equal(120.50m, product.Price);
        Assert.Equal(5, product.Stock);
        Assert.Equal(new ProductPackage(1.25m, 40, 8, 25), product.Package);
    }

    [Fact]
    public async Task Admin_AdjustsTheStock_AndARemovalBelowZeroIsRefusedWithAMessage()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var productId = await SaveProductAsync(factory, "Kit Ajuste Pela Página", stock: 5);
        var admin = await AdminClientAsync(factory, "admin-ajusta@example.com");

        await PostAsync(admin, $"/admin/products/{productId}/adjust-stock", new() { ["delta"] = "10" });
        Assert.Equal(15, (await ProductAsync(factory, "Kit Ajuste Pela Página"))!.Stock);

        await PostAsync(admin, $"/admin/products/{productId}/adjust-stock", new() { ["delta"] = "-100" });
        Assert.Equal(15, (await ProductAsync(factory, "Kit Ajuste Pela Página"))!.Stock);
        Assert.Contains("o estoque ficaria negativo", await PageAsync(admin, "/admin/products"));
    }

    [Fact]
    public async Task Admin_TakesAProductOffSale_AndPutsItBack()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var productId = await SaveProductAsync(factory, "Kit Vai e Volta", stock: 5);
        var admin = await AdminClientAsync(factory, "admin-ativa@example.com");

        await PostAsync(admin, $"/admin/products/{productId}/deactivate");
        Assert.DoesNotContain("Kit Vai e Volta", await PageAsync(admin, "/Catalog"));
        Assert.Contains("Kit Vai e Volta", await PageAsync(admin, "/admin/products"));

        await PostAsync(admin, $"/admin/products/{productId}/activate");
        Assert.Contains("Kit Vai e Volta", await PageAsync(admin, "/Catalog"));
    }

    [Fact]
    public async Task Admin_ActionOnAnUnknownProduct_IsNotFound()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var admin = await AdminClientAsync(factory, "admin-inexistente@example.com");

        var response = await PostAsync(admin, $"/admin/products/{Guid.NewGuid()}/deactivate");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("30,5")]
    [InlineData("0,0005")]
    [InlineData("0.8")]
    [InlineData("abc")]
    public async Task Admin_CreateWithAnInvalidWeight_IsRefusedWithAMessage(string weight)
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var admin = await AdminClientAsync(factory, $"admin-peso-{Guid.NewGuid():N}@example.com");
        var name = $"Kit Peso Inválido {Guid.NewGuid():N}";

        await PostAsync(admin, "/admin/products", new() { ["Name"] = name, ["Price"] = "100,00", ["Stock"] = "1", ["Weight"] = weight, ["WidthCm"] = "30", ["HeightCm"] = "6", ["LengthCm"] = "20" });

        Assert.Null(await ProductAsync(factory, name));
        Assert.Contains("Peso inválido", await PageAsync(admin, "/admin/products"));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("101")]
    [InlineData("-3")]
    public async Task Admin_CreateWithAnInvalidSide_IsRefusedWithAMessage(string side)
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var admin = await AdminClientAsync(factory, $"admin-medida-{Guid.NewGuid():N}@example.com");
        var name = $"Kit Medida Inválida {Guid.NewGuid():N}";

        await PostAsync(admin, "/admin/products", new() { ["Name"] = name, ["Price"] = "100,00", ["Stock"] = "1", ["Weight"] = "0,8", ["WidthCm"] = "30", ["HeightCm"] = side, ["LengthCm"] = "20" });

        Assert.Null(await ProductAsync(factory, name));
        Assert.Contains("As medidas vão de 1 a 100 cm.", await PageAsync(admin, "/admin/products"));
    }

    [Fact]
    public async Task Admin_ChangesTheKitPalette()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var admin = await AdminClientAsync(factory, "admin-cores@example.com");
        var kit = await SaveProductAsync(factory, "Kit Cores Novas", stock: 5);

        await PostAsync(admin, $"/admin/products/{kit}/palette", new() { ["Keys"] = "#E0F2FE", ["Legends"] = "#0c4a6e", ["Accent"] = "#0ea5e9", ["Kind"] = "Modifiers" });

        var saved = (await ProductAsync(factory, "Kit Cores Novas"))!;
        Assert.Equal(new KitPalette("#e0f2fe", "#0c4a6e", "#0ea5e9"), saved.Palette);
        Assert.Equal(KitKind.Modifiers, saved.KitKind);
        Assert.Contains("Cores do kit atualizadas.", await PageAsync(admin, "/admin/products"));
    }

    [Fact]
    public async Task Admin_PaletteWithAnInvalidColor_IsRefused_AndKeepsTheColors()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var admin = await AdminClientAsync(factory, "admin-cor-errada@example.com");
        var kit = await SaveProductAsync(factory, "Kit Cor Errada", stock: 5);

        await PostAsync(admin, $"/admin/products/{kit}/palette", new() { ["Keys"] = "vermelho", ["Legends"] = "#0c4a6e", ["Accent"] = "#0ea5e9" });

        Assert.Equal(KitPalette.Neutral, (await ProductAsync(factory, "Kit Cor Errada"))!.Palette);
        Assert.Contains("Cores recusadas: use o formato #RRGGBB.", await PageAsync(admin, "/admin/products"));
    }

    [Fact]
    public async Task Customer_CannotChangeAPalette()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var customer = await PageClient.LoggedInAsync(factory, "cliente-cores@example.com");
        var kit = await SaveProductAsync(factory, "Kit Cores Do Cliente", stock: 5);

        var response = await PostAsync(customer, $"/admin/products/{kit}/palette", new() { ["Keys"] = "#000000", ["Legends"] = "#000000", ["Accent"] = "#000000" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(KitPalette.Neutral, (await ProductAsync(factory, "Kit Cores Do Cliente"))!.Palette);
    }

    [Fact]
    public async Task Catalog_DrawsEachKitWithItsPalette_AndTheKeysOfItsKind()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();

        var html = await PageAsync(PageClient.Anonymous(factory), "/Catalog");

        Assert.Contains("fill=\"#1e1b4b\"", html);
        Assert.Contains("fill=\"#22c55e\"", html);
        Assert.Contains("fill=\"#fef3c7\"", html);
        Assert.Contains(">Q</text>", html);
        Assert.Contains(">Backspace</text>", html);
        Assert.Contains(">F12</text>", html);
        Assert.Contains("<polygon points=\"12 2 15.09", html);
        Assert.DoesNotContain("width=\"62,5\"", html);
    }

    [Fact]
    public async Task Admin_SeesTheWeightAndTheMeasures()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var admin = await AdminClientAsync(factory, "admin-ve-medidas@example.com");

        var html = await PageAsync(admin, "/admin/products");

        Assert.Contains("name=\"Weight\" value=\"0,3\"", html);
        Assert.Contains("name=\"LengthCm\" value=\"12\"", html);
    }

    private static string CardOf(string html, Guid productId)
    {
        var start = html.IndexOf($"data-admin-product=\"{productId}\"", StringComparison.Ordinal);
        Assert.NotEqual(-1, start);
        var next = html.IndexOf("data-admin-product=\"", start + 1, StringComparison.Ordinal);
        var section = html.IndexOf("data-off-sale-products", start, StringComparison.Ordinal);
        if (section != -1 && (next == -1 || section < next))
        {
            next = section;
        }

        return next == -1 ? html[start..] : html[start..next];
    }

    private static bool IsInTheOffSaleSection(string html, Guid productId)
    {
        var section = html.IndexOf("data-off-sale-products", StringComparison.Ordinal);
        var card = html.IndexOf($"data-admin-product=\"{productId}\"", StringComparison.Ordinal);
        Assert.NotEqual(-1, card);

        return section != -1 && card > section;
    }

    [Fact]
    public async Task Index_OffSaleProducts_GoToACollapsedSectionAtTheEnd_WithTheCount()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var admin = await AdminClientAsync(factory, "admin-fora-de-venda@example.com");
        var onSale = await SaveProductAsync(factory, "Kit Segue À Venda", stock: 5);
        var offSale = await SaveProductAsync(factory, "Kit Guardado No Fim", stock: 5);
        await PostAsync(admin, $"/admin/products/{offSale}/deactivate");
        int offSaleCount;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            offSaleCount = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Products.CountAsync(p => !p.IsActive);
        }

        var html = await PageAsync(admin, "/admin/products");

        Assert.False(IsInTheOffSaleSection(html, onSale));
        Assert.True(IsInTheOffSaleSection(html, offSale));
        Assert.Contains($"Fora de venda ({offSaleCount})</summary>", html);
        var section = html.IndexOf("data-off-sale-products", StringComparison.Ordinal);
        Assert.DoesNotContain(" open", html[html.LastIndexOf("<details", section, StringComparison.Ordinal)..html.IndexOf('>', section)]);
        Assert.Contains("Voltar à venda", CardOf(html, offSale));

        admin.DefaultRequestHeaders.Add("Cookie", ".AspNetCore.Culture=c%3Den-US%7Cuic%3Den-US");
        Assert.Contains($"Off sale ({offSaleCount})</summary>", await PageAsync(admin, "/admin/products"));

        await PostAsync(admin, $"/admin/products/{offSale}/activate");

        Assert.False(IsInTheOffSaleSection(await PageAsync(admin, "/admin/products"), offSale));
    }

    [Fact]
    public async Task Index_EachProduct_IsACardWithItsForms_AndLowStockIsMarked()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var twoLeft = await SaveProductAsync(factory, "Kit Cartão Duas Unidades", 2);
        var none = await SaveProductAsync(factory, "Kit Cartão Zerado", 0);
        var admin = await AdminClientAsync(factory, "admin-cartoes@example.com");

        var html = await PageAsync(admin, "/admin/products");

        Assert.DoesNotContain("<table", html);
        var twoLeftCard = CardOf(html, twoLeft);
        foreach (var action in new[] { "edit", "palette", "adjust-stock", "deactivate" })
        {
            Assert.Contains($"action=\"/admin/products/{twoLeft}/{action}\"", twoLeftCard);
        }
        Assert.Contains("Estoque baixo", twoLeftCard);
        Assert.DoesNotContain("Esgotado", twoLeftCard);
        Assert.Contains("Esgotado", CardOf(html, none));
    }

    [Fact]
    public async Task Index_NewProductForm_FillsWholeRowsOfTwelveColumns()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var admin = await AdminClientAsync(factory, "admin-formulario@example.com");

        var html = await PageAsync(admin, "/admin/products");

        var start = html.IndexOf("data-new-product", StringComparison.Ordinal);
        Assert.NotEqual(-1, start);
        var form = html[start..html.IndexOf("</form>", start, StringComparison.Ordinal)];
        var spans = Regex.Matches(form, @"md:col-span-(\d+)").Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToList();
        Assert.NotEmpty(spans);
        var row = 0;
        foreach (var span in spans)
        {
            row += span;
            Assert.True(row <= 12, $"Uma linha passou de 12 colunas: {string.Join(", ", spans)}");
            row %= 12;
        }
        Assert.Equal(0, row);
    }

    [Fact]
    public async Task Stock_ShowsEveryMovement_AndThatTheStatementMatchesTheStock()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var admin = await AdminClientAsync(factory, "admin-extrato@example.com");
        Guid productId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            productId = await scope.ServiceProvider.GetRequiredService<IProductAdminService>()
                .CreateAsync("Kit Extrato Completo", 100m, 4, TestPackage.Standard);
        }
        await PostAsync(admin, $"/admin/products/{productId}/adjust-stock", new() { ["delta"] = "3" });

        var index = await PageAsync(admin, "/admin/products");
        var html = await PageAsync(admin, $"/admin/products/{productId}/stock");

        Assert.Contains($"href=\"/admin/products/{productId}/stock\"", index);
        Assert.Contains("Kit Extrato Completo", html);
        Assert.Contains("data-stock-balance=\"ok\"", html);
        Assert.Contains("Confere", html);
        Assert.Contains("data-movement=\"Created\" data-quantity=\"4\"", html);
        Assert.Contains("data-movement=\"Adjusted\" data-quantity=\"3\"", html);
        Assert.True(html.IndexOf("data-movement=\"Adjusted\"", StringComparison.Ordinal) < html.IndexOf("data-movement=\"Created\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Stock_OfAKitChangedWithoutAMovement_SaysItDoesNotMatch()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var admin = await AdminClientAsync(factory, "admin-extrato-errado@example.com");
        var productId = await SaveProductAsync(factory, "Kit Sem Extrato", stock: 6);

        var html = await PageAsync(admin, $"/admin/products/{productId}/stock");

        Assert.Contains("data-stock-balance=\"mismatch\"", html);
        Assert.Contains("Não confere", html);
        Assert.Contains("Nenhum movimento ainda.", html);
    }

    [Fact]
    public async Task Stock_ForACustomer_IsForbidden_AndForAnUnknownKit_IsNotFound()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var admin = await AdminClientAsync(factory, "admin-extrato-404@example.com");
        var customer = await PageClient.LoggedInAsync(factory, "cliente-extrato@example.com");
        var productId = await SaveProductAsync(factory, "Kit Extrato Fechado", stock: 1);

        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync($"/admin/products/{productId}/stock")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/admin/products/{Guid.NewGuid()}/stock")).StatusCode);
    }

    [Fact]
    public async Task RestockLevel_IsSavedAndCleared_FromTheCard()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var admin = await AdminClientAsync(factory, "admin-nivel@example.com");
        var productId = await SaveProductAsync(factory, "Kit Com Nível", stock: 4);

        var saved = await PostAsync(admin, $"/admin/products/{productId}/restock-level", new() { ["level"] = "20" });
        var page = await PageAsync(admin, "/admin/products");

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(20, (await ProductAsync(factory, "Kit Com Nível"))!.RestockLevel);
        Assert.Contains("Nível de reposição salvo: 20.", page);
        Assert.Contains($"data-restock-form=\"{productId}\"", page);
        Assert.Matches($"id=\"restock-{productId}\"[^>]*value=\"20\"", page);

        await PostAsync(admin, $"/admin/products/{productId}/restock-level", new() { ["level"] = "" });

        Assert.Null((await ProductAsync(factory, "Kit Com Nível"))!.RestockLevel);
        Assert.Contains("Reposição desligada para este kit.", await PageAsync(admin, "/admin/products"));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-3")]
    [InlineData("10001")]
    [InlineData("abc")]
    public async Task RestockLevel_Invalid_IsRefusedWithAMessage_AndKeepsTheLevel(string level)
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var admin = await AdminClientAsync(factory, $"admin-nivel-invalido-{level}@example.com");
        var productId = await SaveProductAsync(factory, $"Kit Nível Inválido {level}", stock: 4);
        await PostAsync(admin, $"/admin/products/{productId}/restock-level", new() { ["level"] = "12" });

        await PostAsync(admin, $"/admin/products/{productId}/restock-level", new() { ["level"] = level });

        Assert.Equal(12, (await ProductAsync(factory, $"Kit Nível Inválido {level}"))!.RestockLevel);
        Assert.Contains("Nível inválido: use um número de 1 a 10000, ou deixe vazio para não repor.", await PageAsync(admin, "/admin/products"));
    }

    [Fact]
    public async Task RestockLevel_OnAPreOrder_HasNoField_AndIsRefused()
    {
        await using var factory = await postgres.CreateMigratedFactoryAsync();
        var admin = await AdminClientAsync(factory, "admin-nivel-pre-venda@example.com");
        var productId = await TestPreOrders.SaveOpenAsync(factory, "Kit Pré-venda Sem Nível", slots: 10, minimum: 1);

        Assert.DoesNotContain($"data-restock-form=\"{productId}\"", await PageAsync(admin, "/admin/products"));

        await PostAsync(admin, $"/admin/products/{productId}/restock-level", new() { ["level"] = "20" });

        Assert.Null((await ProductAsync(factory, "Kit Pré-venda Sem Nível"))!.RestockLevel);
        Assert.Contains("Pré-venda não tem reposição automática.", await PageAsync(admin, "/admin/products"));
    }

    [Fact]
    public async Task Index_ShowsTheNextAndTheLastRestock_AndTheStatementNamesIt()
    {
        var clock = new FixedClock(RestockSchedule.StartOf(0).AddHours(1));
        await using var factory = await postgres.CreateMigratedFactoryAsync(clock);
        var admin = await AdminClientAsync(factory, "admin-proxima-reposicao@example.com");
        Guid productId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var products = scope.ServiceProvider.GetRequiredService<IProductAdminService>();
            productId = await products.CreateAsync("Kit Reposto Na Página", 100m, 7, TestPackage.Standard);
            await products.ChangeRestockLevelAsync(productId, 20);
            await scope.ServiceProvider.GetRequiredService<IRestocker>().RestockAsync();
        }

        var page = await PageAsync(admin, "/admin/products");
        var statement = await PageAsync(admin, $"/admin/products/{productId}/stock");

        Assert.Contains("Próxima reposição automática: 18/01/2027 09:00", page);
        Assert.Contains("Última reposição: +13 em 04/01/2027 10:00", page);
        Assert.Contains("data-movement=\"Restocked\" data-quantity=\"13\"", statement);
        Assert.Contains("Reposição automática", statement);
        Assert.Contains("data-stock-balance=\"ok\"", statement);

        admin.DefaultRequestHeaders.Add("Cookie", ".AspNetCore.Culture=c%3Den-US%7Cuic%3Den-US");
        var english = await PageAsync(admin, "/admin/products");

        Assert.Contains("Next automatic restock: 1/18/2027 9:00", english);
        Assert.Contains("Last restock: +13 on 1/4/2027 10:00", english);
        Assert.Contains("Automatic restock", await PageAsync(admin, $"/admin/products/{productId}/stock"));
    }
}
