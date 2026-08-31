namespace FiapGames.Payments.Api.Application.Abstractions;

// The one exception type PaymentGatewayChain treats as "try the next
// gateway" — misconfiguration, timeout, or a non-2xx from the provider.
// Any other exception is a real bug and propagates instead of being
// silently swallowed as a fallback trigger. See notes.md 38.
public sealed class PaymentGatewayUnavailableException : Exception
{
    public string GatewayProvider { get; }

    public PaymentGatewayUnavailableException(string gatewayProvider, string reason, Exception? innerException = null)
        : base($"Payment gateway '{gatewayProvider}' unavailable: {reason}", innerException)
    {
        GatewayProvider = gatewayProvider;
    }
}
