using FiapGames.Payments.Api.Application.Abstractions;
using FiapGames.Payments.Api.Application.Gateways;
using FiapGames.Payments.Api.Application.Services;
using FiapGames.Payments.Api.Consumers;
using FiapGames.Payments.Api.Endpoints;
using FiapGames.Payments.Api.Infrastructure.BackgroundServices;
using FiapGames.Payments.Api.Infrastructure.Gateways;
using FiapGames.Payments.Api.Infrastructure.Persistence;
using FiapGames.Payments.Api.Infrastructure.Telemetry;
using FiapGames.Shared.Infrastructure.Extensions;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Prometheus;
using Serilog;
using Serilog.Formatting.Compact;

Log.Logger = new LoggerConfiguration()
    .Enrich.FromLogContext()
    .WriteTo.Console(new CompactJsonFormatter())
    .CreateBootstrapLogger();

var builder = WebApplication.CreateBuilder(args);

// Do not announce the web server ("Server: Kestrel") to every client (notes.md 110).
builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);

builder.Host.UseSerilog((context, services, configuration) => configuration
    .ReadFrom.Configuration(context.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.Console(new CompactJsonFormatter()));

// Built from parts, not a single ConnectionStrings entry, so only the
// password needs to come from a Kubernetes Secret — host/port/database/
// username/schema are non-secret ConfigMap values.
var postgresConnectionString =
    $"Host={builder.Configuration["Postgres:Host"] ?? "localhost"};" +
    $"Port={builder.Configuration["Postgres:Port"] ?? "5432"};" +
    $"Database={builder.Configuration["Postgres:Database"] ?? "fiap_games"};" +
    $"Username={builder.Configuration["Postgres:Username"] ?? "payments_role"};" +
    $"Password={builder.Configuration["Postgres:Password"]};" +
    $"Search Path={builder.Configuration["Postgres:SearchPath"] ?? "payments"}";

builder.Services.AddDbContext<PaymentsDbContext>(options =>
    options.UseNpgsql(postgresConnectionString));

builder.Services.AddJwtAuthentication(builder.Configuration);
builder.Services.AddGlobalExceptionHandling();

builder.Services.AddSingleton<IBusinessMetrics, PrometheusBusinessMetrics>();
builder.Services.AddScoped<IPaymentRepository, PaymentRepository>();
builder.Services.AddScoped<PaymentFinalizationService>();

builder.Services.Configure<SimulatedPaymentGatewayOptions>(
    builder.Configuration.GetSection(SimulatedPaymentGatewayOptions.SectionName));
builder.Services.Configure<PaymentPollingOptions>(
    builder.Configuration.GetSection(PaymentPollingOptions.SectionName));
builder.Services.Configure<AbacatePayOptions>(
    builder.Configuration.GetSection(AbacatePayOptions.SectionName));
builder.Services.Configure<MercadoPagoOptions>(
    builder.Configuration.GetSection(MercadoPagoOptions.SectionName));

// Every provider is registered under all three provider-side interfaces
// it implements, keyed by its own name — this is the whole extension
// point. A future gateway is one new class + these same three lines +
// its name appended to PaymentGateway:Providers below; nothing else in
// this file, the chain, the consumer, or the poller changes. See
// notes.md 38.
builder.Services.AddKeyedScoped<IPaymentGateway, SimulatedPaymentGateway>(SimulatedPaymentGateway.ProviderName);

builder.Services.AddHttpClient<AbacatePayGateway>(client =>
{
    client.BaseAddress = new Uri(builder.Configuration["AbacatePay:BaseUrl"] ?? "https://api.abacatepay.com/v1/");
});
builder.Services.AddKeyedScoped<IPaymentGateway>(AbacatePayGateway.ProviderName, (sp, _) => sp.GetRequiredService<AbacatePayGateway>());
builder.Services.AddKeyedScoped<IPaymentStatusChecker>(AbacatePayGateway.ProviderName, (sp, _) => sp.GetRequiredService<AbacatePayGateway>());
builder.Services.AddKeyedScoped<IPaymentWebhookHandler>(AbacatePayGateway.ProviderName, (sp, _) => sp.GetRequiredService<AbacatePayGateway>());

builder.Services.AddHttpClient<MercadoPagoGateway>(client =>
{
    client.BaseAddress = new Uri(builder.Configuration["MercadoPago:BaseUrl"] ?? "https://api.mercadopago.com/");
});
builder.Services.AddKeyedScoped<IPaymentGateway>(MercadoPagoGateway.ProviderName, (sp, _) => sp.GetRequiredService<MercadoPagoGateway>());
builder.Services.AddKeyedScoped<IPaymentStatusChecker>(MercadoPagoGateway.ProviderName, (sp, _) => sp.GetRequiredService<MercadoPagoGateway>());
builder.Services.AddKeyedScoped<IPaymentWebhookHandler>(MercadoPagoGateway.ProviderName, (sp, _) => sp.GetRequiredService<MercadoPagoGateway>());

// Strategy + Chain of Responsibility, selected by an ordered, comma-
// separated ConfigMap value — swappable with no rebuild, per
// instructions.md §5. "simulated" alone reproduces today's exact
// behavior; "abacatepay,mercadopago,simulated" tries each real gateway in
// turn and always keeps simulated as the guaranteed last resort, per
// notes.md 4's original "fallback when the tunnel misbehaves" resolution.
var paymentGatewayProviders = (builder.Configuration["PaymentGateway:Providers"] ?? SimulatedPaymentGateway.ProviderName)
    .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

builder.Services.AddScoped<IPaymentGateway>(sp => new PaymentGatewayChain(
    paymentGatewayProviders.Select(name => sp.GetRequiredKeyedService<IPaymentGateway>(name)).ToList(),
    sp.GetRequiredService<ILogger<PaymentGatewayChain>>(),
    sp.GetRequiredService<IBusinessMetrics>()));

// Active confirmation path for real gateways — see notes.md 38 for why
// this stands in for the (also built, but dormant) webhook receiver.
builder.Services.AddScoped<PaymentStatusPollingWorker>();
builder.Services.AddHostedService<PaymentStatusPollingService>();

builder.Services.AddMassTransit(x =>
{
    x.AddConsumer<OrderPlacedConsumer>();
    x.AddConsumer<TokenRevokedConsumer>();

    x.UsingRabbitMq((context, cfg) =>
    {
        cfg.Host(
            builder.Configuration["RabbitMq:Host"] ?? "localhost",
            builder.Configuration["RabbitMq:VirtualHost"] ?? "/",
            h =>
            {
                h.Username(builder.Configuration["RabbitMq:Username"] ?? "guest");
                h.Password(builder.Configuration["RabbitMq:Password"] ?? "guest");
            });

        // Explicit, service-scoped endpoint name for consistency with the
        // other services — see orders-api's Program.cs for why relying on
        // MassTransit's default (namespace-blind) naming is unsafe.
        cfg.ReceiveEndpoint("payments-api-order-placed", e =>
        {
            e.ConfigureConsumer<OrderPlacedConsumer>(context);
        });

        cfg.ReceiveEndpoint("payments-api-token-revoked", e =>
        {
            e.ConfigureConsumer<TokenRevokedConsumer>(context);
        });
    });
});

builder.Services.AddHealthChecks();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
    db.Database.Migrate();

    // Fail fast on a cold start: an unknown name in PaymentGateway:Providers
    // (a typo, or a gateway config forgot to register) would otherwise only
    // surface lazily on the first OrderPlacedEvent this pod consumes.
    scope.ServiceProvider.GetRequiredService<IPaymentGateway>();
}

// Prometheus request metrics (latency histogram, count by status code).
// Deliberately the FIRST middleware, outside UseExceptionHandler: an unhandled
// exception only becomes a 500 once the exception handler has run, so metrics
// placed inside it never see that status and silently drop every 5xx -- found
// by measurement (6 real 500s absent from the error-rate panel). It also runs
// before authentication, so 401/403 are counted. The /metrics endpoint is
// cluster-internal only: Kong has no route to it and a NetworkPolicy lets
// only Prometheus reach this pod's port.
app.UseHttpMetrics();

app.UseExceptionHandler();

app.UseSerilogRequestLogging();

// A write authenticated only by the session cookie must carry X-Requested-With (CSRF, notes.md 111).
app.UseCookieCsrfProtection();
app.UseAuthentication();
app.UseAuthorization();

// Shared by two routes below: the bare /version (unauthenticated, reached
// only via kubectl port-forward — not under /api/* so the Ingress can't
// route to it) and /api/payments/version (Admin-gated, reached through the
// Ingress like any other route — the admin dashboard's source for this).
// Same handler, not duplicated logic, registered at two paths because
// nothing else makes the unauthenticated one reachable from a browser.
static IResult GetVersion()
{
    var (sha, buildTime) = FiapGames.Shared.Infrastructure.BuildInfo.Read();
    return Results.Ok(new { sha, buildTime });
}

app.MapHealthChecks("/health");
app.MapMetrics();
app.MapGet("/version", GetVersion);

app.MapPaymentsEndpoints(GetVersion);
app.MapPaymentWebhookEndpoints();

try
{
    app.Run();
}
finally
{
    Log.CloseAndFlush();
}

public partial class Program;
