using FiapGames.Contracts;
using FiapGames.Payments.Api.Application.Abstractions;
using FiapGames.Payments.Api.Application.Services;
using FiapGames.Payments.Api.Domain;
using FiapGames.Payments.Api.Infrastructure.BackgroundServices;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace FiapGames.Payments.Tests;

public class PaymentStatusPollingWorkerTests
{
    private readonly IPaymentRepository _repository = Substitute.For<IPaymentRepository>();
    private readonly IPublishEndpoint _publishEndpoint = Substitute.For<IPublishEndpoint>();
    private readonly IBusinessMetrics _metrics = Substitute.For<IBusinessMetrics>();
    private readonly IPaymentStatusChecker _checker = Substitute.For<IPaymentStatusChecker>();
    private readonly PaymentPollingOptions _options = new() { InitialBackoffSeconds = 2, MaxBackoffSeconds = 30, MaxAttempts = 3 };

    private PaymentStatusPollingWorker BuildSut()
    {
        var services = new ServiceCollection();
        services.AddKeyedSingleton("abacatepay", (_, _) => _checker);
        var provider = services.BuildServiceProvider();

        var finalizer = new PaymentFinalizationService(_repository, _publishEndpoint, _metrics, Substitute.For<ILogger<PaymentFinalizationService>>());
        return new PaymentStatusPollingWorker(_repository, finalizer, provider, Options.Create(_options), Substitute.For<ILogger<PaymentStatusPollingWorker>>());
    }

    private static Payment ProcessingPayment(string gateway = "abacatepay", string? externalReference = "pix_char_123") =>
        new(Guid.NewGuid(), Guid.NewGuid(), 29.99m,
            new PaymentGatewayResult(gateway, PaymentAttemptStatus.Processing, externalReference, "{}", "{}"),
            DateTime.UtcNow);

    [Fact]
    public async Task PollDueAsync_WhenCheckerResolvesApproved_FinalizesAndPublishes()
    {
        var payment = ProcessingPayment();
        _repository.GetDuePollsAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns([payment]);
        _repository.GetByOrderIdAsync(payment.OrderId, Arg.Any<CancellationToken>()).Returns(payment);
        _checker.CheckStatusAsync(payment.ExternalReference!, Arg.Any<CancellationToken>())
            .Returns(new PaymentStatusCheckResult(PaymentAttemptStatus.Approved, "{\"status\":\"PAID\"}"));

        var sut = BuildSut();
        await sut.PollDueAsync(CancellationToken.None);

        Assert.Equal(PaymentAttemptStatus.Approved, payment.Status);
        await _publishEndpoint.Received(1).Publish(Arg.Any<PaymentProcessedEvent>(), Arg.Any<CancellationToken>());
        _metrics.Received(1).PaymentFinalized("abacatepay", PaymentStatus.Approved);
    }

    [Fact]
    public async Task FinalizeAsync_WhenAlreadyFinalized_DoesNotCountAgain()
    {
        var payment = ProcessingPayment();
        _repository.GetByOrderIdAsync(payment.OrderId, Arg.Any<CancellationToken>()).Returns(payment);
        var finalizer = new PaymentFinalizationService(_repository, _publishEndpoint, _metrics, Substitute.For<ILogger<PaymentFinalizationService>>());

        Assert.True(await finalizer.FinalizeAsync(payment.OrderId, PaymentAttemptStatus.Rejected, "{}"));
        Assert.False(await finalizer.FinalizeAsync(payment.OrderId, PaymentAttemptStatus.Rejected, "{}"));

        _metrics.Received(1).PaymentFinalized("abacatepay", PaymentStatus.Rejected);
        _metrics.ReceivedWithAnyArgs(1).PaymentFinalized(default!, default);
    }

    [Fact]
    public async Task FinalizeAsync_WhenPaymentDoesNotExist_DoesNotCount()
    {
        _repository.GetByOrderIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns((Payment?)null);
        var finalizer = new PaymentFinalizationService(_repository, _publishEndpoint, _metrics, Substitute.For<ILogger<PaymentFinalizationService>>());

        Assert.False(await finalizer.FinalizeAsync(Guid.NewGuid(), PaymentAttemptStatus.Approved, "{}"));

        _metrics.DidNotReceiveWithAnyArgs().PaymentFinalized(default!, default);
    }

    [Fact]
    public async Task PollDueAsync_WhenStillProcessing_ReschedulesWithBackoffAndDoesNotPublish()
    {
        var payment = ProcessingPayment();
        _repository.GetDuePollsAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns([payment]);
        _checker.CheckStatusAsync(payment.ExternalReference!, Arg.Any<CancellationToken>())
            .Returns(new PaymentStatusCheckResult(PaymentAttemptStatus.Processing, "{\"status\":\"PENDING\"}"));

        var sut = BuildSut();
        var before = DateTime.UtcNow;
        await sut.PollDueAsync(CancellationToken.None);

        Assert.Equal(PaymentAttemptStatus.Processing, payment.Status);
        Assert.Equal(1, payment.PollAttempts);
        Assert.True(payment.NextPollAtUtc > before.AddSeconds(_options.InitialBackoffSeconds - 1));
        await _repository.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
        await _publishEndpoint.DidNotReceiveWithAnyArgs().Publish(default(PaymentProcessedEvent)!, default);
    }

    [Fact]
    public async Task PollDueAsync_WhenMaxAttemptsExceeded_ForcesRejectedAndPublishes()
    {
        var payment = ProcessingPayment();
        // Simulate two prior attempts already recorded.
        payment.ScheduleNextPoll(DateTime.UtcNow);
        payment.ScheduleNextPoll(DateTime.UtcNow);
        _repository.GetDuePollsAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns([payment]);
        _repository.GetByOrderIdAsync(payment.OrderId, Arg.Any<CancellationToken>()).Returns(payment);
        _checker.CheckStatusAsync(payment.ExternalReference!, Arg.Any<CancellationToken>())
            .Returns(new PaymentStatusCheckResult(PaymentAttemptStatus.Processing, "{\"status\":\"PENDING\"}"));

        var sut = BuildSut();
        await sut.PollDueAsync(CancellationToken.None);

        Assert.Equal(PaymentAttemptStatus.Rejected, payment.Status);
        await _publishEndpoint.Received(1).Publish(Arg.Any<PaymentProcessedEvent>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PollDueAsync_WhenCheckerThrows_ReschedulesInsteadOfFailingOutright()
    {
        var payment = ProcessingPayment();
        _repository.GetDuePollsAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns([payment]);
        _checker.CheckStatusAsync(payment.ExternalReference!, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<PaymentStatusCheckResult>(new HttpRequestException("timeout")));

        var sut = BuildSut();
        await sut.PollDueAsync(CancellationToken.None);

        Assert.Equal(PaymentAttemptStatus.Processing, payment.Status);
        Assert.Equal(1, payment.PollAttempts);
    }

    [Fact]
    public async Task PollDueAsync_WhenNoCheckerRegisteredForGateway_SkipsWithoutThrowing()
    {
        var payment = ProcessingPayment(gateway: "mercadopago");
        _repository.GetDuePollsAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns([payment]);

        var sut = BuildSut();
        await sut.PollDueAsync(CancellationToken.None);

        Assert.Equal(PaymentAttemptStatus.Processing, payment.Status);
        Assert.Equal(0, payment.PollAttempts);
    }
}
