namespace FiapGames.Payments.Api.Application.Abstractions;

// Built and fully wired now, but scoped for a future production
// deployment with a stable public Ingress — this local topology has no
// tunnel, so nothing ever reaches this path today. The active path for
// this pass is IPaymentStatusChecker (polling). Both converge on the same
// idempotent Payment.Finalize via PaymentFinalizationService, so if this
// ever goes live alongside the poller, whichever fires first wins and the
// other is a harmless no-op. See notes.md 3, 38 and instructions.md §5.2.
//
// OrderId is parsed straight out of the verified payload — both gateways
// echo it back via the metadata they were given at charge time (see
// AbacatePayGateway/MercadoPagoGateway ChargeAsync), so no reverse lookup
// by ExternalReference is needed.
public sealed record WebhookVerificationResult(bool IsValid, Guid? OrderId, PaymentAttemptStatus? Status, string ResponsePayload);

public interface IPaymentWebhookHandler
{
    // Must verify the provider's signature before trusting rawBody — the
    // one piece of genuine production security work in this project
    // (instructions.md §5.2). An invalid/missing signature returns
    // IsValid: false and the caller must publish nothing.
    Task<WebhookVerificationResult> VerifyAndParseAsync(string rawBody, IHeaderDictionary headers, CancellationToken cancellationToken = default);
}
