using System.Net;
using System.Security.Cryptography;
using System.Text;
using FiapGames.Payments.Api.Application.Abstractions;
using FiapGames.Payments.Api.Infrastructure.Gateways;
using FiapGames.Payments.Tests.TestSupport;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace FiapGames.Payments.Tests;

public class MercadoPagoGatewayTests
{
    private static MercadoPagoGateway BuildSut(FakeHttpMessageHandler handler, string? accessToken = "test-access-token") =>
        new(handler.ToHttpClient(new Uri("https://api.mercadopago.com/")),
            Options.Create(new MercadoPagoOptions { AccessToken = accessToken, WebhookSecret = "test-webhook-secret" }),
            Substitute.For<ILogger<MercadoPagoGateway>>());

    [Fact]
    public async Task ChargeAsync_WhenNoAccessTokenConfigured_ThrowsUnavailable()
    {
        var sut = BuildSut(new FakeHttpMessageHandler(), accessToken: null);

        await Assert.ThrowsAsync<PaymentGatewayUnavailableException>(() => sut.ChargeAsync(Guid.NewGuid(), 29.99m));
    }

    [Fact]
    public async Task ChargeAsync_WhenCreateReturnsNonSuccess_ThrowsUnavailable()
    {
        var handler = new FakeHttpMessageHandler().Enqueue(HttpStatusCode.BadRequest, "{\"message\":\"invalid\"}");
        var sut = BuildSut(handler);

        await Assert.ThrowsAsync<PaymentGatewayUnavailableException>(() => sut.ChargeAsync(Guid.NewGuid(), 29.99m));
    }

    [Fact]
    public async Task ChargeAsync_OnSuccess_ReturnsProcessingWithExternalReferenceAndTriggersSandboxSimulate()
    {
        var handler = new FakeHttpMessageHandler()
            .Enqueue(HttpStatusCode.Created, "{\"id\":123456789,\"status\":\"pending\"}")
            .Enqueue(HttpStatusCode.OK, "{\"status\":\"approved\"}");
        var sut = BuildSut(handler);

        var result = await sut.ChargeAsync(Guid.NewGuid(), 29.99m);

        Assert.Equal(PaymentAttemptStatus.Processing, result.Status);
        Assert.Equal("123456789", result.ExternalReference);
        Assert.Equal("mercadopago", result.Provider);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains("v1/payments", handler.Requests[0].RequestUri!.ToString());
        Assert.Contains("sandbox/simulate", handler.Requests[1].RequestUri!.ToString());
        Assert.True(handler.Requests[0].Headers.Contains("X-Idempotency-Key"));
    }

    [Fact]
    public async Task ChargeAsync_OnSuccess_ExtractsPixQrCodeFieldsFromTransactionData()
    {
        var handler = new FakeHttpMessageHandler()
            .Enqueue(HttpStatusCode.Created, "{\"id\":123456789,\"status\":\"pending\",\"point_of_interaction\":{\"transaction_data\":{\"qr_code\":\"00020126...copy-paste-code\",\"qr_code_base64\":\"iVBORw0KG==\"}}}")
            .Enqueue(HttpStatusCode.OK, "{\"status\":\"approved\"}");
        var sut = BuildSut(handler);

        var result = await sut.ChargeAsync(Guid.NewGuid(), 29.99m);

        Assert.Equal("00020126...copy-paste-code", result.PixCopyPasteCode);
        Assert.Equal("iVBORw0KG==", result.PixQrCodeBase64);
    }

    [Fact]
    public async Task ChargeAsync_WhenTransactionDataIsMissing_LeavesPixFieldsNull()
    {
        var handler = new FakeHttpMessageHandler()
            .Enqueue(HttpStatusCode.Created, "{\"id\":123456789,\"status\":\"pending\"}")
            .Enqueue(HttpStatusCode.OK, "{\"status\":\"approved\"}");
        var sut = BuildSut(handler);

        var result = await sut.ChargeAsync(Guid.NewGuid(), 29.99m);

        Assert.Null(result.PixCopyPasteCode);
        Assert.Null(result.PixQrCodeBase64);
    }

    [Theory]
    [InlineData("approved", PaymentAttemptStatus.Approved)]
    [InlineData("pending", PaymentAttemptStatus.Processing)]
    [InlineData("in_process", PaymentAttemptStatus.Processing)]
    [InlineData("rejected", PaymentAttemptStatus.Rejected)]
    [InlineData("cancelled", PaymentAttemptStatus.Rejected)]
    [InlineData("refunded", PaymentAttemptStatus.Rejected)]
    [InlineData("in_mediation", PaymentAttemptStatus.Rejected)]
    public async Task CheckStatusAsync_MapsProviderVocabularyToLocalStatus(string providerStatus, PaymentAttemptStatus expected)
    {
        var handler = new FakeHttpMessageHandler()
            .Enqueue(HttpStatusCode.OK, $"{{\"id\":123456789,\"status\":\"{providerStatus}\"}}");
        var sut = BuildSut(handler);

        var result = await sut.CheckStatusAsync("123456789");

        Assert.Equal(expected, result.Status);
    }

    // Dormant path — nothing in the local topology reaches this today
    // (see notes.md 38), but it's real shipped code and needs coverage.
    [Fact]
    public async Task VerifyAndParseAsync_WithValidSignature_ParsesOrderIdAndStatus()
    {
        var sut = BuildSut(new FakeHttpMessageHandler());
        var orderId = Guid.NewGuid();
        var body = $"{{\"status\":\"approved\",\"metadata\":{{\"external_id\":\"{orderId}\"}}}}";
        var headers = new HeaderDictionary { ["x-signature"] = ComputeHex(body, "test-webhook-secret") };

        var result = await sut.VerifyAndParseAsync(body, headers);

        Assert.True(result.IsValid);
        Assert.Equal(orderId, result.OrderId);
        Assert.Equal(PaymentAttemptStatus.Approved, result.Status);
    }

    [Fact]
    public async Task VerifyAndParseAsync_WithInvalidSignature_IsInvalid()
    {
        var sut = BuildSut(new FakeHttpMessageHandler());
        var body = $"{{\"status\":\"approved\",\"metadata\":{{\"external_id\":\"{Guid.NewGuid()}\"}}}}";
        var headers = new HeaderDictionary { ["x-signature"] = "not-the-right-signature" };

        var result = await sut.VerifyAndParseAsync(body, headers);

        Assert.False(result.IsValid);
    }

    private static string ComputeHex(string payload, string secret)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    }
}
