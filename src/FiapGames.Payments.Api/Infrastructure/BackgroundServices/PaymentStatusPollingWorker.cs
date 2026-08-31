using FiapGames.Payments.Api.Application.Abstractions;
using FiapGames.Payments.Api.Application.Services;
using FiapGames.Payments.Api.Domain;
using Microsoft.Extensions.Options;

namespace FiapGames.Payments.Api.Infrastructure.BackgroundServices;

public sealed class PaymentPollingOptions
{
    public const string SectionName = "PaymentGateway:Polling";

    // Scan cadence — how often PaymentStatusPollingService looks for due
    // Processing rows. Separate from each row's own backoff schedule.
    public int IntervalSeconds { get; set; } = 2;

    public int InitialBackoffSeconds { get; set; } = 2;

    public int MaxBackoffSeconds { get; set; } = 30;

    // Beyond this many attempts a still-Processing payment is forced to
    // Rejected — an order must eventually settle one way or the other
    // (Order's one-way Pending -> Paid | Failed rule), it can't hang
    // forever because a sandbox provider never resolved.
    public int MaxAttempts { get; set; } = 10;
}

// The actual per-tick polling logic, split out from PaymentStatusPollingService
// (the BackgroundService timing loop) so it's directly unit-testable
// without driving a hosted service. Active confirmation path for this
// pass — see notes.md 38 for why polling stands in for the
// architecturally-preferred webhook design (IPaymentWebhookHandler, built
// but dormant) in this local-only topology.
public sealed class PaymentStatusPollingWorker
{
    private readonly IPaymentRepository _repository;
    private readonly PaymentFinalizationService _finalizer;
    private readonly IServiceProvider _services;
    private readonly PaymentPollingOptions _options;
    private readonly ILogger<PaymentStatusPollingWorker> _logger;

    public PaymentStatusPollingWorker(
        IPaymentRepository repository,
        PaymentFinalizationService finalizer,
        IServiceProvider services,
        IOptions<PaymentPollingOptions> options,
        ILogger<PaymentStatusPollingWorker> logger)
    {
        _repository = repository;
        _finalizer = finalizer;
        _services = services;
        _options = options.Value;
        _logger = logger;
    }

    public async Task PollDueAsync(CancellationToken cancellationToken)
    {
        var due = await _repository.GetDuePollsAsync(DateTime.UtcNow, cancellationToken);
        foreach (var payment in due)
        {
            await PollOneAsync(payment, cancellationToken);
        }
    }

    private async Task PollOneAsync(Payment payment, CancellationToken cancellationToken)
    {
        var checker = _services.GetKeyedService<IPaymentStatusChecker>(payment.Gateway);
        if (checker is null)
        {
            _logger.LogWarning(
                "No IPaymentStatusChecker registered for gateway '{Gateway}' (order {OrderId}) — was it removed from PaymentGateway:Providers? Skipping this tick.",
                payment.Gateway, payment.OrderId);
            return;
        }

        if (payment.ExternalReference is null)
        {
            _logger.LogWarning("Payment for order {OrderId} is Processing but has no ExternalReference — cannot poll. Skipping.", payment.OrderId);
            return;
        }

        PaymentAttemptStatus? resolvedStatus = null;
        string? resolvedPayload = null;

        try
        {
            var result = await checker.CheckStatusAsync(payment.ExternalReference, cancellationToken);
            if (result.Status != PaymentAttemptStatus.Processing)
            {
                resolvedStatus = result.Status;
                resolvedPayload = result.ResponsePayload;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A transient failure checking status is not the same as a
            // failed payment — fall through to the reschedule/timeout
            // branch below rather than failing the order outright.
            _logger.LogWarning(ex, "Status check failed for order {OrderId} against {Gateway} — will retry", payment.OrderId, payment.Gateway);
        }

        if (resolvedStatus is not null)
        {
            await _finalizer.FinalizeAsync(payment.OrderId, resolvedStatus.Value, resolvedPayload!, cancellationToken);
            return;
        }

        if (payment.PollAttempts + 1 >= _options.MaxAttempts)
        {
            _logger.LogWarning("Payment for order {OrderId} exceeded {MaxAttempts} poll attempts — forcing Rejected", payment.OrderId, _options.MaxAttempts);
            var timeoutPayload = $"{{\"reason\":\"polling_timed_out\",\"attempts\":{payment.PollAttempts + 1}}}";
            await _finalizer.FinalizeAsync(payment.OrderId, PaymentAttemptStatus.Rejected, timeoutPayload, cancellationToken);
            return;
        }

        var backoffSeconds = Math.Min(_options.InitialBackoffSeconds * Math.Pow(2, payment.PollAttempts), _options.MaxBackoffSeconds);
        payment.ScheduleNextPoll(DateTime.UtcNow.AddSeconds(backoffSeconds));
        await _repository.SaveChangesAsync(cancellationToken);
    }
}
