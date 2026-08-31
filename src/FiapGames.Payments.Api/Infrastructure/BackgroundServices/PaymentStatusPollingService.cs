using Microsoft.Extensions.Options;

namespace FiapGames.Payments.Api.Infrastructure.BackgroundServices;

// Thin timing loop — the actual per-tick logic lives in
// PaymentStatusPollingWorker (scoped, directly unit-testable). This class
// just owns the interval and the per-tick DI scope. Single-replica
// assumption: this project runs one pod per service locally
// (payments-api/k8s/values.yaml replicaCount: 1), so no distributed
// claim/lock across replicas is needed here.
public sealed class PaymentStatusPollingService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly PaymentPollingOptions _options;
    private readonly ILogger<PaymentStatusPollingService> _logger;

    public PaymentStatusPollingService(
        IServiceScopeFactory scopeFactory,
        IOptions<PaymentPollingOptions> options,
        ILogger<PaymentStatusPollingService> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(_options.IntervalSeconds, 1));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var worker = scope.ServiceProvider.GetRequiredService<PaymentStatusPollingWorker>();
                await worker.PollDueAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Unexpected failure while polling payment statuses");
            }

            try
            {
                await Task.Delay(interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
