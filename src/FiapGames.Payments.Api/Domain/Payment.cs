using FiapGames.Contracts;
using FiapGames.Payments.Api.Application.Abstractions;
using FiapGames.Shared.Kernel.Entities;

namespace FiapGames.Payments.Api.Domain;

// One record per order — no refunds/chargebacks means the payment
// lifecycle collapses to a single attempt. See notes.md 11. A real
// gateway's attempt can sit Processing for a while (see notes.md 38) but
// still resolves to exactly one row, never one row per gateway tried.
public sealed class Payment : Entity
{
    public Guid OrderId { get; private set; }

    public Guid UserId { get; private set; }

    public Guid GameId { get; private set; }

    public decimal Price { get; private set; }

    public PaymentAttemptStatus Status { get; private set; }

    // Whichever gateway in the chain actually produced the result —
    // read from PaymentGatewayResult.Provider, not the chain's own
    // identity. See PaymentGatewayChain.
    public string Gateway { get; private set; } = string.Empty;

    // The real provider's own charge/payment id. Null for the simulated
    // gateway. Used by PaymentStatusPollingService to poll, and would be
    // used by the (currently dormant) webhook path to cross-check.
    public string? ExternalReference { get; private set; }

    // The actual request/response payloads exchanged with the gateway —
    // an admin can inspect the real transaction, not a summary. Updated
    // in place when a Processing payment is finalized.
    public string RequestPayload { get; private set; } = string.Empty;

    public string ResponsePayload { get; private set; } = string.Empty;

    // Present only for a real PIX gateway's Processing result — null for
    // the simulated gateway. See notes.md 40.
    public string? PixCopyPasteCode { get; private set; }

    public string? PixQrCodeBase64 { get; private set; }

    public DateTime ProcessedAtUtc { get; private set; }

    // Null once finalized. Drives PaymentStatusPollingService's per-tick
    // due-set query — see IPaymentRepository.GetDuePollsAsync.
    public DateTime? NextPollAtUtc { get; private set; }

    public int PollAttempts { get; private set; }

    private Payment() { }

    public Payment(Guid orderId, Guid userId, Guid gameId, decimal price, PaymentGatewayResult result, DateTime initialPollDelayFromUtc)
    {
        OrderId = orderId;
        UserId = userId;
        GameId = gameId;
        Price = price;
        Status = result.Status;
        Gateway = result.Provider;
        ExternalReference = result.ExternalReference;
        RequestPayload = result.RequestPayload;
        ResponsePayload = result.ResponsePayload;
        PixCopyPasteCode = result.PixCopyPasteCode;
        PixQrCodeBase64 = result.PixQrCodeBase64;
        ProcessedAtUtc = DateTime.UtcNow;
        NextPollAtUtc = result.Status == PaymentAttemptStatus.Processing ? initialPollDelayFromUtc : null;
    }

    // Idempotent by design: a no-op once already finalized, so the poller
    // and the (scoped-for-later) webhook path can safely converge on this
    // same call without a race turning into a double-publish. See
    // PaymentFinalizationService and notes.md 38.
    public bool Finalize(PaymentAttemptStatus finalStatus, string responsePayload)
    {
        if (Status != PaymentAttemptStatus.Processing)
            return false;

        Status = finalStatus;
        ResponsePayload = responsePayload;
        ProcessedAtUtc = DateTime.UtcNow;
        NextPollAtUtc = null;
        Touch();
        return true;
    }

    public void ScheduleNextPoll(DateTime nextPollAtUtc)
    {
        PollAttempts++;
        NextPollAtUtc = nextPollAtUtc;
        Touch();
    }

    public PaymentStatus ToContractStatus() => Status switch
    {
        PaymentAttemptStatus.Approved => PaymentStatus.Approved,
        PaymentAttemptStatus.Rejected => PaymentStatus.Rejected,
        _ => throw new InvalidOperationException($"Payment for order {OrderId} is still Processing — cannot translate to a contract status yet.")
    };
}
