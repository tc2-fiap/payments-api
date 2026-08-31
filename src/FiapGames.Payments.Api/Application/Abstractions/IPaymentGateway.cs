namespace FiapGames.Payments.Api.Application.Abstractions;

// payments-api-local outcome vocabulary — deliberately NOT the shared
// Contracts.PaymentStatus (Approved/Rejected only, fixed across 3 services
// per instructions.md §8 and notes.md 21). Processing must never leave
// this service — PaymentProcessedEvent only ever carries a final outcome.
// See notes.md 38.
public enum PaymentAttemptStatus
{
    Processing,
    Approved,
    Rejected
}

// What was sent to the gateway and what it returned — captured verbatim
// (as JSON) so an admin can inspect the real transaction, not a summary.
// Even the simulated gateway populates these, as a clearly-labeled
// synthetic decision record, so the admin view has something real to
// render regardless of which gateway is active.
//
// Provider identifies whichever gateway actually produced this result —
// when IPaymentGateway is a PaymentGatewayChain, that's not necessarily
// the same as any single gateway's own identity. ExternalReference is the
// real provider's own charge/payment id, used later to poll (or, once a
// public Ingress exists, to correlate an inbound webhook) — null for the
// simulated gateway, which never leaves Processing.
public sealed record PaymentGatewayResult(
    string Provider,
    PaymentAttemptStatus Status,
    string? ExternalReference,
    string RequestPayload,
    string ResponsePayload,
    // Present only for a real PIX gateway's Processing result — the
    // simulated gateway (and any non-PIX outcome) leaves these null. See
    // notes.md 40.
    string? PixCopyPasteCode = null,
    string? PixQrCodeBase64 = null);

// Anti-corruption boundary: no other service ever learns whether the
// outcome came from a simulator or a real provider. See instructions.md
// §4.4 and §5.
public interface IPaymentGateway
{
    string Provider { get; }

    Task<PaymentGatewayResult> ChargeAsync(Guid orderId, decimal price, CancellationToken cancellationToken = default);
}
