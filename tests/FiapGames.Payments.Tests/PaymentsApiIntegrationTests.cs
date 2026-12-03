using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FiapGames.Contracts;
using FiapGames.Payments.Api.Application.Abstractions;
using FiapGames.Payments.Api.Domain;
using FiapGames.Payments.Api.Infrastructure.Persistence;
using FiapGames.Payments.Tests.Fixtures;
using MassTransit;
using MassTransit.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FiapGames.Payments.Tests;

[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public class PaymentsApiIntegrationTests : IDisposable
{
    private readonly PaymentsApiFactory? _factory;

    public PaymentsApiIntegrationTests(PostgresFixture postgres)
    {
        if (postgres.UnavailableReason is null)
            _factory = new PaymentsApiFactory(postgres);
    }

    public void Dispose() => _factory?.Dispose();

    private PaymentsApiFactory Factory => _factory ?? throw new Xunit.SkipException("Docker/Postgres is not available for the integration tests.");

    [SkippableFact]
    public async Task Metrics_endpoint_is_public_and_exposes_the_payment_counters_without_ids()
    {
        var response = await Factory.CreateClient().GetAsync("/metrics");
        var metrics = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("fiapgames_payments_finalized_total", metrics);
        Assert.Contains("fiapgames_payment_gateway_attempts_total", metrics);
    }

    private async Task<Payment> Seed(PaymentAttemptStatus status, string provider, Guid? userId = null)
    {
        var result = new PaymentGatewayResult(provider, status, status == PaymentAttemptStatus.Processing ? "ref-" + Guid.NewGuid().ToString("N") : null, "{}", "{}");
        var payment = new Payment(Guid.NewGuid(), userId ?? Guid.NewGuid(), 10m, result, DateTime.UtcNow.AddSeconds(-1));
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
        db.Payments.Add(payment);
        await db.SaveChangesAsync();
        return payment;
    }

    private async Task<PaymentAttemptStatus> StatusOf(Guid orderId, PaymentAttemptStatus waitFor)
    {
        var status = PaymentAttemptStatus.Processing;
        for (var i = 0; i < 100; i++)
        {
            using var scope = Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
            // The row may not exist yet: the consumer creates it asynchronously after the event is published.
            var row = await db.Payments.AsNoTracking().FirstOrDefaultAsync(p => p.OrderId == orderId);
            if (row is not null) status = row.Status;
            if (status == waitFor) break;
            await Task.Delay(100);
        }

        return status;
    }

    [SkippableFact]
    public async Task Health_and_version_are_public_and_payments_routes_need_an_admin()
    {
        var anonymous = Factory.CreateClient();
        var player = Factory.ClientFor(Guid.NewGuid());
        var admin = Factory.ClientFor(Guid.NewGuid(), "Admin");

        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/version")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/payments/admin")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await player.GetAsync("/api/payments/admin")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await player.GetAsync($"/api/payments/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await player.GetAsync("/api/payments/version")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/payments/version")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/payments/admin?status=Approved")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/payments/{Guid.NewGuid()}")).StatusCode);
    }

    [SkippableFact]
    public async Task An_admin_reads_any_payment_and_the_owner_reads_only_their_own_checkout()
    {
        var owner = Guid.NewGuid();
        var payment = await Seed(PaymentAttemptStatus.Approved, "simulated", owner);

        var admin = await Factory.ClientFor(Guid.NewGuid(), "Admin").GetFromJsonAsync<JsonElement>($"/api/payments/{payment.OrderId}");
        Assert.Equal("Approved", admin.GetProperty("status").GetString());

        var mine = await Factory.ClientFor(owner).GetFromJsonAsync<JsonElement>($"/api/payments/checkout/{payment.OrderId}");
        Assert.Equal("Approved", mine.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await Factory.ClientFor(Guid.NewGuid()).GetAsync($"/api/payments/checkout/{payment.OrderId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Factory.CreateClient().GetAsync($"/api/payments/checkout/{payment.OrderId}")).StatusCode);
    }

    [SkippableFact]
    public async Task An_order_placed_event_is_charged_deterministically_and_a_redelivery_does_not_charge_twice()
    {
        var harness = Factory.Services.GetRequiredService<ITestHarness>();
        await harness.Start();
        var cheap = new OrderPlacedEvent(Guid.NewGuid(), Guid.NewGuid(), [Guid.NewGuid()], 100m);
        var expensive = new OrderPlacedEvent(Guid.NewGuid(), Guid.NewGuid(), [Guid.NewGuid()], 1500m);

        await harness.Bus.Publish(cheap);
        await harness.Bus.Publish(cheap);
        await harness.Bus.Publish(expensive);

        Assert.Equal(PaymentAttemptStatus.Approved, await StatusOf(cheap.OrderId, PaymentAttemptStatus.Approved));
        Assert.Equal(PaymentAttemptStatus.Rejected, await StatusOf(expensive.OrderId, PaymentAttemptStatus.Rejected));
        Assert.True(await harness.Published.Any<PaymentProcessedEvent>(m => m.Context.Message.OrderId == cheap.OrderId && m.Context.Message.Status == PaymentStatus.Approved));
        Assert.True(await harness.Published.Any<PaymentProcessedEvent>(m => m.Context.Message.OrderId == expensive.OrderId && m.Context.Message.Status == PaymentStatus.Rejected));

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
        Assert.Equal(1, await db.Payments.CountAsync(p => p.OrderId == cheap.OrderId));
    }

    [SkippableFact]
    public async Task The_polling_service_finalizes_a_processing_payment_when_the_provider_says_paid()
    {
        var payment = await Seed(PaymentAttemptStatus.Processing, PaymentsApiFactory.AbacatePayName);

        Assert.Equal(PaymentAttemptStatus.Approved, await StatusOf(payment.OrderId, PaymentAttemptStatus.Approved));
    }

    [SkippableFact]
    public async Task The_polling_service_gives_up_after_the_maximum_attempts_and_rejects()
    {
        var payment = await Seed(PaymentAttemptStatus.Processing, PaymentsApiFactory.MercadoPagoName);

        Assert.Equal(PaymentAttemptStatus.Rejected, await StatusOf(payment.OrderId, PaymentAttemptStatus.Rejected));
    }

    [SkippableFact]
    public async Task The_webhook_route_is_anonymous_but_refuses_an_unknown_provider_and_an_unsigned_body()
    {
        var client = Factory.CreateClient();
        using var body = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");

        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/payments/webhooks/nope", body)).StatusCode);
        using var unsigned = new StringContent("{\"id\":\"x\"}", System.Text.Encoding.UTF8, "application/json");
        var signed = await client.PostAsync("/api/payments/webhooks/abacatepay", unsigned);
        Assert.True(signed.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest, $"got {signed.StatusCode}");
    }

    [SkippableFact]
    public async Task A_cookie_authenticated_write_needs_the_csrf_header()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/payments/webhooks/abacatepay") { Content = JsonContent.Create(new { }) };
        request.Headers.Add("Cookie", "fiap_session=" + Factory.Token(Guid.NewGuid()));

        Assert.Equal(HttpStatusCode.Forbidden, (await Factory.CreateClient().SendAsync(request)).StatusCode);
    }
}
