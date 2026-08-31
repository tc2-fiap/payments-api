using FiapGames.Contracts;
using FiapGames.Payments.Api.Application.Abstractions;
using MassTransit;

namespace FiapGames.Payments.Api.Application.Services;

// The single convergence point for both confirmation triggers —
// PaymentStatusPollingService (active) and the webhook receiver (built,
// scoped for a future production deployment). Whichever calls first wins;
// Payment.Finalize is itself idempotent, so a second call — a duplicate
// webhook delivery, or a poll tick racing a webhook — is a harmless
// no-op. See notes.md 38.
public sealed class PaymentFinalizationService
{
    private readonly IPaymentRepository _repository;
    private readonly IPublishEndpoint _publishEndpoint;
    private readonly ILogger<PaymentFinalizationService> _logger;

    public PaymentFinalizationService(IPaymentRepository repository, IPublishEndpoint publishEndpoint, ILogger<PaymentFinalizationService> logger)
    {
        _repository = repository;
        _publishEndpoint = publishEndpoint;
        _logger = logger;
    }

    public async Task<bool> FinalizeAsync(Guid orderId, PaymentAttemptStatus finalStatus, string responsePayload, CancellationToken cancellationToken = default)
    {
        var payment = await _repository.GetByOrderIdAsync(orderId, cancellationToken);
        if (payment is null)
        {
            _logger.LogWarning("Received a confirmation for order {OrderId} but no Payment row exists — ignoring", orderId);
            return false;
        }

        if (!payment.Finalize(finalStatus, responsePayload))
        {
            _logger.LogInformation("Payment for order {OrderId} was already finalized — ignoring duplicate confirmation", orderId);
            return false;
        }

        await _repository.SaveChangesAsync(cancellationToken);

        await _publishEndpoint.Publish(
            new PaymentProcessedEvent(payment.OrderId, payment.UserId, payment.GameId, payment.ToContractStatus()),
            cancellationToken);

        _logger.LogInformation("Payment for order {OrderId} finalized as {Status}", orderId, finalStatus);
        return true;
    }
}
