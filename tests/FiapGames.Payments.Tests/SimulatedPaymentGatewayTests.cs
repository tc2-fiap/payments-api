using FiapGames.Payments.Api.Application.Abstractions;
using FiapGames.Payments.Api.Application.Gateways;
using Microsoft.Extensions.Options;

namespace FiapGames.Payments.Tests;

public class SimulatedPaymentGatewayTests
{
    private readonly SimulatedPaymentGateway _sut = new(
        Options.Create(new SimulatedPaymentGatewayOptions { ProcessingDelaySeconds = 0 }));

    [Theory]
    [InlineData(29.99, PaymentAttemptStatus.Approved)]
    [InlineData(0.01, PaymentAttemptStatus.Approved)]
    [InlineData(999.00, PaymentAttemptStatus.Approved)] // exactly 999.00 is not > 999.00
    [InlineData(999.01, PaymentAttemptStatus.Rejected)] // > 999.00 -> insufficient funds
    [InlineData(1500.00, PaymentAttemptStatus.Rejected)]
    [InlineData(49.13, PaymentAttemptStatus.Rejected)] // ends in .13 -> generic decline
    [InlineData(100.13, PaymentAttemptStatus.Rejected)]
    [InlineData(49.31, PaymentAttemptStatus.Approved)] // digits reversed, not .13
    public async Task ChargeAsync_IsDeterministicByPriceRule(decimal price, PaymentAttemptStatus expected)
    {
        var result = await _sut.ChargeAsync(Guid.NewGuid(), price);

        Assert.Equal(expected, result.Status);
    }

    [Fact]
    public async Task ChargeAsync_SamePriceAlwaysProducesSameOutcome()
    {
        var orderId = Guid.NewGuid();

        var first = await _sut.ChargeAsync(orderId, 29.99m);
        var second = await _sut.ChargeAsync(orderId, 29.99m);

        Assert.Equal(first.Status, second.Status);
    }

    [Fact]
    public async Task ChargeAsync_PopulatesRequestAndResponsePayloads()
    {
        var result = await _sut.ChargeAsync(Guid.NewGuid(), 29.99m);

        Assert.Contains("29.99", result.RequestPayload);
        Assert.Contains("Approved", result.ResponsePayload);
    }

    [Fact]
    public async Task ChargeAsync_NeverReturnsProcessing()
    {
        var result = await _sut.ChargeAsync(Guid.NewGuid(), 29.99m);

        Assert.NotEqual(PaymentAttemptStatus.Processing, result.Status);
        Assert.Null(result.ExternalReference);
    }

    [Fact]
    public async Task ChargeAsync_NeverPopulatesPixQrCodeFields()
    {
        var result = await _sut.ChargeAsync(Guid.NewGuid(), 29.99m);

        Assert.Null(result.PixCopyPasteCode);
        Assert.Null(result.PixQrCodeBase64);
    }

    [Fact]
    public void Provider_IsSimulated()
    {
        Assert.Equal("simulated", _sut.Provider);
    }
}
