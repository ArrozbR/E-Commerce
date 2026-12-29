using KeycapStore.Application.Identity;
using KeycapStore.Application.Notifications;
using KeycapStore.Application.Orders;
using KeycapStore.Application.Payments;
using KeycapStore.Infrastructure;
using KeycapStore.Infrastructure.Orders;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

using Testcontainers.PostgreSql;

namespace KeycapStore.IntegrationTests.Fixtures;

public sealed class PostgresFixture : IAsyncLifetime
{
    public PostgreSqlContainer Container { get; } =
        new PostgreSqlBuilder("postgres:17-alpine").Build();

    public Task InitializeAsync() => Container.StartAsync();

    public Task DisposeAsync() => Container.DisposeAsync().AsTask();

    public WebApplicationFactory<Program> CreateFactory() => new WebApplicationFactory<Program>()
    .WithWebHostBuilder(builder =>
    {
        builder.UseSetting("ConnectionStrings:Default", Container.GetConnectionString());
        builder.UseSetting("Stripe:SecretKey", "sk_test_fake_key_for_tests");
        builder.UseSetting("Stripe:WebhookSecret", StripeWebhookSigner.TestSecret);
        builder.UseSetting("Stripe:PublishableKey", "pk_test_chave_publicavel_de_teste");
        builder.UseSetting("Authentication:Google:ClientId", "cliente-de-teste.apps.googleusercontent.com");
        builder.UseSetting("Authentication:Google:ClientSecret", "segredo-de-teste");
        builder.UseSetting("MelhorEnvio:Token", "token-de-teste");
        builder.UseSetting("MelhorEnvio:ContactEmail", "contato-de-teste@example.com");
        builder.UseSetting("AccountLimits:LoginPerMinute", "1000");
        builder.UseSetting("AccountLimits:RegisterPerHour", "1000");
        builder.UseSetting("AccountLimits:ForgotPasswordPer15Minutes", "1000");
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IPaymentGateway>(new FakePaymentGateway());
            services.AddSingleton<IShippingQuotes>(new FakeShippingQuotes());
            services.AddSingleton<IEmailSender>(new FakeEmailSender());
            services.Remove(services.Single(d => d.ImplementationType == typeof(OrderMaintenanceJob)));
        });
    });

    public async Task<WebApplicationFactory<Program>> CreateMigratedFactoryAsync()
    {
        var factory = CreateFactory();
        await factory.Services.MigrateDatabaseAsync();
        return factory;
    }

    public async Task<WebApplicationFactory<Program>> CreateMigratedFactoryAsync(FakeGoogleAccount google)
    {
        var factory = CreateFactory()
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(google);
                services.PostConfigure<AuthenticationOptions>(options =>
                    options.SchemeMap[ExternalProviders.Google].HandlerType = typeof(FakeGoogleHandler));
            }));
        await factory.Services.MigrateDatabaseAsync();
        return factory;
    }

    public async Task<WebApplicationFactory<Program>> CreateMigratedFactoryAsync(FixedClock clock)
    {
        var factory = CreateFactory()
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(clock)));
        await factory.Services.MigrateDatabaseAsync();
        return factory;
    }

    public async Task<WebApplicationFactory<Program>> CreateMigratedFactoryAsync(IPaymentGateway payments)
    {
        var factory = CreateFactory()
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton(payments)));
        await factory.Services.MigrateDatabaseAsync();
        return factory;
    }

    public async Task<WebApplicationFactory<Program>> CreateMigratedFactoryAsync(FakeEmailSender email)
    {
        var factory = CreateFactory()
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<IEmailSender>(email)));
        await factory.Services.MigrateDatabaseAsync();
        return factory;
    }

    public async Task<WebApplicationFactory<Program>> CreateMigratedFactoryAsync(FakeShippingQuotes shipping)
    {
        var factory = CreateFactory()
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<IShippingQuotes>(shipping)));
        await factory.Services.MigrateDatabaseAsync();
        return factory;
    }
}
