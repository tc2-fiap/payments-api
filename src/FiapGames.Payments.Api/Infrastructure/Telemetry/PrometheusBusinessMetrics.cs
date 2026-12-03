using FiapGames.Contracts;
using FiapGames.Payments.Api.Application.Abstractions;
using FiapGames.Payments.Api.Application.Gateways;
using FiapGames.Payments.Api.Infrastructure.Gateways;
using Prometheus;

namespace FiapGames.Payments.Api.Infrastructure.Telemetry;

/// <summary>Counters exposed on /metrics (scraped by Prometheus, shown on the Grafana business dashboard).</summary>
public sealed class PrometheusBusinessMetrics : IBusinessMetrics
{
    public const string UnknownGateway = "unknown";

    // The gateways this service knows. Anything else (a typo in config, a future provider not yet listed here) is
    // counted as "unknown" so the number of series stays bounded.
    private static readonly string[] KnownGateways =
    [
        SimulatedPaymentGateway.ProviderName,
        AbacatePayGateway.ProviderName,
        MercadoPagoGateway.ProviderName,
        UnknownGateway
    ];

    private readonly Counter _finalized;
    private readonly Counter _attempts;

    // A registry can be passed in so tests read their own counters; the application uses the default one (the one /metrics serves).
    public PrometheusBusinessMetrics(IMetricFactory? factory = null)
    {
        factory ??= Metrics.DefaultFactory;

        _finalized = factory.CreateCounter(
            "fiapgames_payments_finalized_total",
            "Payments finalized (PaymentProcessedEvent published) by gateway and contract status.",
            new CounterConfiguration { LabelNames = ["gateway", "status"] });
        _attempts = factory.CreateCounter(
            "fiapgames_payment_gateway_attempts_total",
            "Gateway charge attempts by gateway and result.",
            new CounterConfiguration { LabelNames = ["gateway", "result"] });

        // Every series exists from the first scrape, at zero, so rate() and "no payments yet" both work.
        foreach (var gateway in KnownGateways)
        {
            foreach (var status in Enum.GetValues<PaymentStatus>()) _finalized.WithLabels(gateway, Label(status)).Publish();
            foreach (var success in new[] { true, false }) _attempts.WithLabels(gateway, Label(success)).Publish();
        }
    }

    public void PaymentFinalized(string gateway, PaymentStatus status) =>
        _finalized.WithLabels(Normalize(gateway), Label(status)).Inc();

    public void PaymentGatewayAttempt(string gateway, bool success) =>
        _attempts.WithLabels(Normalize(gateway), Label(success)).Inc();

    public static string Normalize(string? gateway)
    {
        var name = gateway?.Trim().ToLowerInvariant();
        return name is not null && Array.IndexOf(KnownGateways, name) >= 0 ? name : UnknownGateway;
    }

    public static string Label(PaymentStatus status) => status switch
    {
        PaymentStatus.Approved => "approved",
        PaymentStatus.Rejected => "rejected",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null)
    };

    public static string Label(bool success) => success ? "success" : "error";
}
