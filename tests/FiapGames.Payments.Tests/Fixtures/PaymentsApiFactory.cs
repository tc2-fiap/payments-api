using System.Net.Http.Headers;
using System.Security.Cryptography;
using FiapGames.Payments.Api.Application.Abstractions;
using FiapGames.Payments.Api.Consumers;
using FiapGames.Shared.Infrastructure.Auth;
using FiapGames.Shared.Infrastructure.Settings;
using MassTransit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace FiapGames.Payments.Tests.Fixtures;

/// <summary>
/// The real payments-api (Program.cs, endpoints, authentication, migrations, the simulated gateway chain, the polling
/// service) in memory against the fixture's Postgres. RabbitMQ is replaced by MassTransit's in-memory harness; the two real
/// gateways' status checkers are replaced by fakes so the polling path can be driven without a provider.
/// </summary>
public sealed class PaymentsApiFactory : WebApplicationFactory<Program>
{
    public const string AbacatePayName = "abacatepay";
    public const string MercadoPagoName = "mercadopago";

    private readonly PostgresFixture _postgres;
    private readonly string _privatePem;
    private readonly string _publicPem;

    public IPaymentStatusChecker ApprovingChecker { get; } = Substitute.For<IPaymentStatusChecker>();

    public IPaymentStatusChecker FailingChecker { get; } = Substitute.For<IPaymentStatusChecker>();

    public PaymentsApiFactory(PostgresFixture postgres)
    {
        _postgres = postgres;
        using var rsa = RSA.Create(2048);
        _privatePem = rsa.ExportPkcs8PrivateKeyPem();
        _publicPem = rsa.ExportSubjectPublicKeyInfoPem();

        ApprovingChecker.CheckStatusAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new PaymentStatusCheckResult(PaymentAttemptStatus.Approved, "{\"status\":\"PAID\"}"));
        FailingChecker.CheckStatusAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<PaymentStatusCheckResult>(_ => throw new HttpRequestException("provider unreachable"));
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        builder.UseSetting("Postgres:Host", _postgres.Host);
        builder.UseSetting("Postgres:Port", _postgres.Port.ToString());
        builder.UseSetting("Postgres:Database", "postgres");
        builder.UseSetting("Postgres:Username", "postgres");
        builder.UseSetting("Postgres:Password", "postgres");
        builder.UseSetting("Postgres:SearchPath", "public");
        builder.UseSetting("Jwt:PublicKeyPem", _publicPem);
        builder.UseSetting("Jwt:PrivateKeyPem", _privatePem);
        builder.UseSetting("Jwt:Issuer", "FiapGames");
        builder.UseSetting("Jwt:Audience", "FiapGames.Client");
        builder.UseSetting("PaymentGateway:ProcessingDelaySeconds", "0");
        builder.UseSetting("PaymentGateway:Polling:IntervalSeconds", "1");
        builder.UseSetting("PaymentGateway:Polling:InitialBackoffSeconds", "1");
        builder.UseSetting("PaymentGateway:Polling:MaxAttempts", "1");

        builder.ConfigureTestServices(services =>
        {
            RemoveRabbitMqBus(services);
            services.AddMassTransitTestHarness(x =>
            {
                x.AddConsumer<OrderPlacedConsumer>();
                x.AddConsumer<TokenRevokedConsumer>();
            });

            services.AddKeyedScoped(AbacatePayName, (_, _) => ApprovingChecker);
            services.AddKeyedScoped(MercadoPagoName, (_, _) => FailingChecker);
        });
    }

    // MassTransit 8.3 has no public "remove my registration": drop every descriptor it added so the harness can register
    // the same consumers on an in-memory bus instead of RabbitMQ.
    private static void RemoveRabbitMqBus(IServiceCollection services)
    {
        var mt = services.Where(d =>
            (d.ServiceType.Assembly.GetName().Name?.StartsWith("MassTransit", StringComparison.Ordinal) ?? false)
            || (d.ImplementationType?.Assembly.GetName().Name?.StartsWith("MassTransit", StringComparison.Ordinal) ?? false)).ToList();
        foreach (var descriptor in mt)
            services.Remove(descriptor);
    }

    public string Token(Guid userId, string role = "Player")
    {
        var settings = Options.Create(new JwtSettings
        {
            PrivateKeyPem = _privatePem, PublicKeyPem = _publicPem, Issuer = "FiapGames", Audience = "FiapGames.Client", ExpiryMinutes = 30
        });
        return new JwtTokenService(settings).GenerateToken(userId, $"{userId:N}@test.local", role);
    }

    public HttpClient ClientFor(Guid userId, string role = "Player")
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(userId, role));
        return client;
    }
}
