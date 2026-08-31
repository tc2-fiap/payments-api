using System.Text.Json;
using FiapGames.Payments.Api.Application.Abstractions;
using Microsoft.Extensions.Options;

namespace FiapGames.Payments.Api.Application.Gateways;

public sealed class SimulatedPaymentGatewayOptions
{
    public const string SectionName = "PaymentGateway";

    public int ProcessingDelaySeconds { get; set; } = 5;
}

// Deterministic, never Random — see instructions.md §5.1 and notes.md 6.
// A random approve/reject would make every scenario in bdd.md flaky.
public sealed class SimulatedPaymentGateway : IPaymentGateway
{
    // Named constant, not a magic string, so Program.cs's DI keying and
    // the config value that selects this gateway can never drift apart —
    // see notes.md 38 for why this is a plain string (not an enum): a
    // future gateway must be addable via config alone, and a Kubernetes
    // ConfigMap value is a string regardless.
    public const string ProviderName = "simulated";

    private readonly SimulatedPaymentGatewayOptions _options;

    public string Provider => ProviderName;

    public SimulatedPaymentGateway(IOptions<SimulatedPaymentGatewayOptions> options)
    {
        _options = options.Value;
    }

    public async Task<PaymentGatewayResult> ChargeAsync(Guid orderId, decimal price, CancellationToken cancellationToken = default)
    {
        // Keeps the intermediate Pending state observable in a demo —
        // without it the cascade completes in ~50ms. See instructions.md §5.1.
        if (_options.ProcessingDelaySeconds > 0)
            await Task.Delay(TimeSpan.FromSeconds(_options.ProcessingDelaySeconds), cancellationToken);

        var requestPayload = JsonSerializer.Serialize(new
        {
            gateway = Provider,
            orderId,
            price
        });

        string rule;
        PaymentAttemptStatus status;
        if (price > 999.00m)
        {
            rule = "price_over_999";
            status = PaymentAttemptStatus.Rejected;
        }
        else if (EndsInThirteenCents(price))
        {
            rule = "price_ends_in_13_cents";
            status = PaymentAttemptStatus.Rejected;
        }
        else
        {
            rule = "default";
            status = PaymentAttemptStatus.Approved;
        }

        // Not a real HTTP transcript — this gateway makes no outbound
        // call — but the deterministic decision that stands in for one,
        // recorded so the admin audit view has something real to show
        // regardless of which gateway is active.
        var responsePayload = JsonSerializer.Serialize(new
        {
            gateway = Provider,
            status = status.ToString(),
            ruleApplied = rule
        });

        return new PaymentGatewayResult(Provider, status, ExternalReference: null, requestPayload, responsePayload);
    }

    private static bool EndsInThirteenCents(decimal price)
    {
        var cents = (int)decimal.Round(price * 100m, 0) % 100;
        return cents == 13;
    }
}
