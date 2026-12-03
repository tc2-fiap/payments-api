using FiapGames.Payments.Api.Application.Abstractions;

namespace FiapGames.Payments.Api.Application.Gateways;

// Strategy + Chain of Responsibility, selected by PaymentGateway:Providers
// (an ordered, comma-separated list). Itself an IPaymentGateway, so
// OrderPlacedConsumer never knows a chain exists at all — it depends on
// the same abstraction whether there's one gateway configured or five.
// Adding a new provider is one new class + one DI registration + one
// name appended to config — no change here. See notes.md 38.
public sealed class PaymentGatewayChain : IPaymentGateway
{
    private readonly IReadOnlyList<IPaymentGateway> _orderedGateways;
    private readonly ILogger<PaymentGatewayChain> _logger;
    private readonly IBusinessMetrics _metrics;

    public string Provider => "chain";

    public PaymentGatewayChain(IReadOnlyList<IPaymentGateway> orderedGateways, ILogger<PaymentGatewayChain> logger, IBusinessMetrics metrics)
    {
        _metrics = metrics;
        _orderedGateways = orderedGateways;
        _logger = logger;
    }

    public async Task<PaymentGatewayResult> ChargeAsync(Guid orderId, decimal price, CancellationToken cancellationToken = default)
    {
        foreach (var gateway in _orderedGateways)
        {
            try
            {
                var result = await gateway.ChargeAsync(orderId, price, cancellationToken);
                _metrics.PaymentGatewayAttempt(gateway.Provider, success: true);
                return result;
            }
            catch (PaymentGatewayUnavailableException ex)
            {
                _metrics.PaymentGatewayAttempt(gateway.Provider, success: false);
                // Runtime-failure-triggered fallback: only this specific
                // exception falls through — anything else is a real bug
                // and propagates instead of being silently swallowed.
                _logger.LogWarning(ex, "Gateway {Gateway} unavailable for order {OrderId}, falling through to next in chain", gateway.Provider, orderId);
            }
        }

        throw new PaymentGatewayUnavailableException("chain", "no configured gateway was available for this charge");
    }
}
