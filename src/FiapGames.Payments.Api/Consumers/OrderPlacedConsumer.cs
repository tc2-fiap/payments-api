using FiapGames.Contracts;
using FiapGames.Payments.Api.Application.Abstractions;
using FiapGames.Payments.Api.Domain;
using FiapGames.Payments.Api.Infrastructure.BackgroundServices;
using MassTransit;
using Microsoft.Extensions.Options;

namespace FiapGames.Payments.Api.Consumers;

public sealed class OrderPlacedConsumer : IConsumer<OrderPlacedEvent>
{
    private readonly IPaymentGateway _gateway;
    private readonly IPaymentRepository _repository;
    private readonly PaymentPollingOptions _pollingOptions;
    private readonly IBusinessMetrics _metrics;
    private readonly ILogger<OrderPlacedConsumer> _logger;

    public OrderPlacedConsumer(
        IPaymentGateway gateway,
        IPaymentRepository repository,
        IOptions<PaymentPollingOptions> pollingOptions,
        IBusinessMetrics metrics,
        ILogger<OrderPlacedConsumer> logger)
    {
        _gateway = gateway;
        _repository = repository;
        _pollingOptions = pollingOptions.Value;
        _metrics = metrics;
        _logger = logger;
    }

    public async Task Consume(ConsumeContext<OrderPlacedEvent> context)
    {
        var message = context.Message;

        // Idempotent: a redelivered OrderPlacedEvent must not charge twice
        // or create a second Payment row for the same order — this also
        // covers a redelivery while the existing row is still Processing.
        if (await _repository.ExistsForOrderAsync(message.OrderId, context.CancellationToken))
        {
            _logger.LogInformation("Skipping duplicate OrderPlacedEvent for order {OrderId} — already processed", message.OrderId);
            return;
        }

        _logger.LogInformation("Processing payment for order {OrderId} at price {Price}", message.OrderId, message.TotalPrice);

        var result = await _gateway.ChargeAsync(message.OrderId, message.TotalPrice, context.CancellationToken);

        var initialPollAt = DateTime.UtcNow.AddSeconds(_pollingOptions.InitialBackoffSeconds);
        var payment = new Payment(message.OrderId, message.UserId, message.TotalPrice, result, initialPollAt);
        await _repository.AddAsync(payment, context.CancellationToken);
        await _repository.SaveChangesAsync(context.CancellationToken);

        if (result.Status == PaymentAttemptStatus.Processing)
        {
            // A real gateway's outcome isn't known yet — PaymentStatusPollingService
            // (or, once live, the webhook path) finalizes this row and
            // publishes PaymentProcessedEvent later. See notes.md 38.
            _logger.LogInformation("Payment for order {OrderId} is Processing via {Gateway} — awaiting confirmation", message.OrderId, result.Provider);
            return;
        }

        var contractStatus = payment.ToContractStatus();
        await context.Publish(new PaymentProcessedEvent(message.OrderId, message.UserId, contractStatus));

        // An outcome decided at creation (the simulated gateway) never goes through PaymentFinalizationService.
        _metrics.PaymentFinalized(payment.Gateway, contractStatus);

        _logger.LogInformation("Payment for order {OrderId} resulted in {Status}", message.OrderId, result.Status);
    }
}
