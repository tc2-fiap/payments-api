using FiapGames.Payments.Api.Application.Abstractions;
using FiapGames.Payments.Api.Application.Gateways;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace FiapGames.Payments.Tests;

public class PaymentGatewayChainTests
{
    private readonly ILogger<PaymentGatewayChain> _logger = Substitute.For<ILogger<PaymentGatewayChain>>();
    private readonly IBusinessMetrics _metrics = Substitute.For<IBusinessMetrics>();

    [Fact]
    public async Task ChargeAsync_WhenFirstGatewaySucceeds_OnlyFirstIsCalled()
    {
        var first = Substitute.For<IPaymentGateway>();
        var second = Substitute.For<IPaymentGateway>();
        var expected = new PaymentGatewayResult("first", PaymentAttemptStatus.Approved, null, "{}", "{}");
        first.ChargeAsync(Arg.Any<Guid>(), Arg.Any<decimal>(), Arg.Any<CancellationToken>()).Returns(expected);

        var sut = new PaymentGatewayChain([first, second], _logger, _metrics);

        var result = await sut.ChargeAsync(Guid.NewGuid(), 29.99m);

        Assert.Same(expected, result);
        await second.DidNotReceiveWithAnyArgs().ChargeAsync(default, default, default);
        _metrics.Received(1).PaymentGatewayAttempt(Arg.Any<string>(), true);
        _metrics.DidNotReceive().PaymentGatewayAttempt(Arg.Any<string>(), false);
    }

    [Fact]
    public async Task ChargeAsync_WhenFirstGatewayUnavailable_FallsThroughToSecond()
    {
        var first = Substitute.For<IPaymentGateway>();
        first.Provider.Returns("first");
        var second = Substitute.For<IPaymentGateway>();
        var expected = new PaymentGatewayResult("second", PaymentAttemptStatus.Approved, null, "{}", "{}");
        first.ChargeAsync(Arg.Any<Guid>(), Arg.Any<decimal>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new PaymentGatewayUnavailableException("first", "misconfigured"));
        second.Provider.Returns("second");
        second.ChargeAsync(Arg.Any<Guid>(), Arg.Any<decimal>(), Arg.Any<CancellationToken>()).Returns(expected);

        var sut = new PaymentGatewayChain([first, second], _logger, _metrics);

        var result = await sut.ChargeAsync(Guid.NewGuid(), 29.99m);

        Assert.Same(expected, result);
        _metrics.Received(1).PaymentGatewayAttempt("first", false);
        _metrics.Received(1).PaymentGatewayAttempt("second", true);
    }

    [Fact]
    public async Task ChargeAsync_WhenAllGatewaysUnavailable_Throws()
    {
        var first = Substitute.For<IPaymentGateway>();
        first.Provider.Returns("first");
        var second = Substitute.For<IPaymentGateway>();
        second.Provider.Returns("second");
        first.ChargeAsync(Arg.Any<Guid>(), Arg.Any<decimal>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new PaymentGatewayUnavailableException("first", "down"));
        second.ChargeAsync(Arg.Any<Guid>(), Arg.Any<decimal>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new PaymentGatewayUnavailableException("second", "down"));

        var sut = new PaymentGatewayChain([first, second], _logger, _metrics);

        await Assert.ThrowsAsync<PaymentGatewayUnavailableException>(() => sut.ChargeAsync(Guid.NewGuid(), 29.99m));
    }

    [Fact]
    public async Task ChargeAsync_WhenGatewayThrowsUnrelatedException_PropagatesWithoutFallingThrough()
    {
        var first = Substitute.For<IPaymentGateway>();
        var second = Substitute.For<IPaymentGateway>();
        first.ChargeAsync(Arg.Any<Guid>(), Arg.Any<decimal>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("a real bug"));

        var sut = new PaymentGatewayChain([first, second], _logger, _metrics);

        await Assert.ThrowsAsync<InvalidOperationException>(() => sut.ChargeAsync(Guid.NewGuid(), 29.99m));
        await second.DidNotReceiveWithAnyArgs().ChargeAsync(default, default, default);
    }
}
