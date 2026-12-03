using FiapGames.Contracts;
using FiapGames.Payments.Api.Application.Abstractions;
using FiapGames.Payments.Api.Consumers;
using FiapGames.Payments.Api.Infrastructure.BackgroundServices;
using MassTransit;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace FiapGames.Payments.Tests;

public class OrderPlacedConsumerTests
{
    private readonly IPaymentGateway _gateway = Substitute.For<IPaymentGateway>();
    private readonly IPaymentRepository _repository = Substitute.For<IPaymentRepository>();
    private readonly IBusinessMetrics _metrics = Substitute.For<IBusinessMetrics>();
    private readonly OrderPlacedConsumer _sut;

    public OrderPlacedConsumerTests()
    {
        _gateway.Provider.Returns("simulated");
        var logger = Substitute.For<ILogger<OrderPlacedConsumer>>();
        var pollingOptions = Options.Create(new PaymentPollingOptions { InitialBackoffSeconds = 2 });
        _sut = new OrderPlacedConsumer(_gateway, _repository, pollingOptions, _metrics, logger);
    }

    [Fact]
    public async Task Consume_WhenPaymentAlreadyExistsForOrder_SkipsWithoutChargingAgain()
    {
        var message = new OrderPlacedEvent(Guid.NewGuid(), Guid.NewGuid(), new[] { Guid.NewGuid() }, 29.99m);
        _repository.ExistsForOrderAsync(message.OrderId, Arg.Any<CancellationToken>()).Returns(true);

        var context = Substitute.For<ConsumeContext<OrderPlacedEvent>>();
        context.Message.Returns(message);

        await _sut.Consume(context);

        await _gateway.DidNotReceiveWithAnyArgs().ChargeAsync(default, default, default);
        _metrics.DidNotReceiveWithAnyArgs().PaymentFinalized(default!, default);
        await _repository.DidNotReceive().AddAsync(Arg.Any<FiapGames.Payments.Api.Domain.Payment>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Consume_WhenGatewayApproves_ChargesPersistsAndPublishesImmediately()
    {
        var message = new OrderPlacedEvent(Guid.NewGuid(), Guid.NewGuid(), new[] { Guid.NewGuid() }, 29.99m);
        _repository.ExistsForOrderAsync(message.OrderId, Arg.Any<CancellationToken>()).Returns(false);
        _gateway.ChargeAsync(message.OrderId, message.TotalPrice, Arg.Any<CancellationToken>())
            .Returns(new PaymentGatewayResult("simulated", PaymentAttemptStatus.Approved, null, "{}", "{}"));

        var context = Substitute.For<ConsumeContext<OrderPlacedEvent>>();
        context.Message.Returns(message);

        await _sut.Consume(context);

        await _repository.Received(1).AddAsync(Arg.Any<FiapGames.Payments.Api.Domain.Payment>(), Arg.Any<CancellationToken>());
        await _repository.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
        await context.Received(1).Publish(Arg.Is<PaymentProcessedEvent>(e => e.Status == PaymentStatus.Approved), Arg.Any<CancellationToken>());
        _metrics.Received(1).PaymentFinalized("simulated", PaymentStatus.Approved);
    }

    [Fact]
    public async Task Consume_WhenGatewayResultIsProcessing_PersistsButDoesNotPublishYet()
    {
        var message = new OrderPlacedEvent(Guid.NewGuid(), Guid.NewGuid(), new[] { Guid.NewGuid() }, 29.99m);
        _repository.ExistsForOrderAsync(message.OrderId, Arg.Any<CancellationToken>()).Returns(false);
        _gateway.ChargeAsync(message.OrderId, message.TotalPrice, Arg.Any<CancellationToken>())
            .Returns(new PaymentGatewayResult("abacatepay", PaymentAttemptStatus.Processing, "pix_char_123", "{}", "{}"));

        var context = Substitute.For<ConsumeContext<OrderPlacedEvent>>();
        context.Message.Returns(message);

        await _sut.Consume(context);

        await _repository.Received(1).AddAsync(Arg.Any<FiapGames.Payments.Api.Domain.Payment>(), Arg.Any<CancellationToken>());
        await _repository.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
        await context.DidNotReceive().Publish(Arg.Any<PaymentProcessedEvent>(), Arg.Any<CancellationToken>());
        _metrics.DidNotReceiveWithAnyArgs().PaymentFinalized(default!, default);
    }
}
