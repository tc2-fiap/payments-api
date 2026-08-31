namespace FiapGames.Payments.Api.Application.Abstractions;

// Active confirmation path for this pass — PaymentStatusPollingService
// calls this on a backoff schedule for any Payment still Processing.
// SimulatedPaymentGateway never implements this: it never returns
// Processing in the first place (ISP — no gateway is forced to implement
// a confirmation surface it never needs). See notes.md 38.
public sealed record PaymentStatusCheckResult(PaymentAttemptStatus Status, string ResponsePayload);

public interface IPaymentStatusChecker
{
    Task<PaymentStatusCheckResult> CheckStatusAsync(string externalReference, CancellationToken cancellationToken = default);
}
