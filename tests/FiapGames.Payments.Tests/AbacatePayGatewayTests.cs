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

public class AbacatePayGatewayTests
{
    private static AbacatePayGateway BuildSut(FakeHttpMessageHandler handler, string? apiKey = "test-api-key") =>
        new(handler.ToHttpClient(new Uri("https://api.abacatepay.com/v1/")),
            Options.Create(new AbacatePayOptions { ApiKey = apiKey, WebhookSecret = "test-webhook-secret" }),
            Substitute.For<ILogger<AbacatePayGateway>>());

    [Fact]
    public async Task ChargeAsync_WhenNoApiKeyConfigured_ThrowsUnavailable()
    {
        var sut = BuildSut(new FakeHttpMessageHandler(), apiKey: null);

        await Assert.ThrowsAsync<PaymentGatewayUnavailableException>(() => sut.ChargeAsync(Guid.NewGuid(), 29.99m));
    }

    [Fact]
    public async Task ChargeAsync_WhenCreateReturnsNonSuccess_ThrowsUnavailable()
    {
        var handler = new FakeHttpMessageHandler().Enqueue(HttpStatusCode.Unauthorized, "{\"error\":\"invalid key\"}");
        var sut = BuildSut(handler);

        await Assert.ThrowsAsync<PaymentGatewayUnavailableException>(() => sut.ChargeAsync(Guid.NewGuid(), 29.99m));
    }

    [Fact]
    public async Task ChargeAsync_OnSuccess_ReturnsProcessingWithExternalReferenceAndTriggersSimulate()
    {
        var handler = new FakeHttpMessageHandler()
            .Enqueue(HttpStatusCode.OK, "{\"data\":{\"id\":\"pix_char_123\",\"status\":\"PENDING\"},\"error\":null}")
            .Enqueue(HttpStatusCode.OK, "{\"data\":{\"id\":\"pix_char_123\",\"status\":\"PENDING\"},\"error\":null}");
        var sut = BuildSut(handler);

        var result = await sut.ChargeAsync(Guid.NewGuid(), 29.99m);

        Assert.Equal(PaymentAttemptStatus.Processing, result.Status);
        Assert.Equal("pix_char_123", result.ExternalReference);
        Assert.Equal("abacatepay", result.Provider);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains("pixQrCode/create", handler.Requests[0].RequestUri!.ToString());
        Assert.Contains("pixQrCode/simulate-payment", handler.Requests[1].RequestUri!.ToString());
    }

    [Fact]
    public async Task ChargeAsync_OnSuccess_ExtractsPixQrCodeFields()
    {
        var handler = new FakeHttpMessageHandler()
            .Enqueue(HttpStatusCode.OK, "{\"data\":{\"id\":\"pix_char_123\",\"status\":\"PENDING\",\"brCode\":\"00020126...copy-paste-code\",\"brCodeBase64\":\"data:image/png;base64,iVBORw0KG==\"},\"error\":null}")
            .Enqueue(HttpStatusCode.OK, "{\"data\":{\"id\":\"pix_char_123\"},\"error\":null}");
        var sut = BuildSut(handler);

        var result = await sut.ChargeAsync(Guid.NewGuid(), 29.99m);

        Assert.Equal("00020126...copy-paste-code", result.PixCopyPasteCode);
        Assert.Equal("data:image/png;base64,iVBORw0KG==", result.PixQrCodeBase64);
    }

    [Fact]
    public async Task ChargeAsync_WhenSimulateTriggerFails_ChargeStillSucceeds()
    {
        var handler = new FakeHttpMessageHandler()
            .Enqueue(HttpStatusCode.OK, "{\"data\":{\"id\":\"pix_char_123\"},\"error\":null}")
            .Enqueue(HttpStatusCode.InternalServerError, "{}");
        var sut = BuildSut(handler);

        var result = await sut.ChargeAsync(Guid.NewGuid(), 29.99m);

        Assert.Equal(PaymentAttemptStatus.Processing, result.Status);
    }

    [Theory]
    [InlineData("PAID", PaymentAttemptStatus.Approved)]
    [InlineData("PENDING", PaymentAttemptStatus.Processing)]
    [InlineData("EXPIRED", PaymentAttemptStatus.Rejected)]
    [InlineData("CANCELLED", PaymentAttemptStatus.Rejected)]
    [InlineData("REFUNDED", PaymentAttemptStatus.Rejected)]
    public async Task CheckStatusAsync_MapsProviderVocabularyToLocalStatus(string providerStatus, PaymentAttemptStatus expected)
    {
        var handler = new FakeHttpMessageHandler()
            .Enqueue(HttpStatusCode.OK, $"{{\"data\":{{\"status\":\"{providerStatus}\"}},\"error\":null}}");
        var sut = BuildSut(handler);

        var result = await sut.CheckStatusAsync("pix_char_123");

        Assert.Equal(expected, result.Status);
    }

    // Dormant path — nothing in the local topology reaches this today
    // (see notes.md 38), but it's real shipped code and needs coverage.
    [Fact]
    public async Task VerifyAndParseAsync_WithValidSignature_ParsesOrderIdAndStatus()
    {
        var sut = BuildSut(new FakeHttpMessageHandler());
        var orderId = Guid.NewGuid();
        var body = $"{{\"data\":{{\"status\":\"PAID\",\"metadata\":{{\"externalId\":\"{orderId}\"}}}}}}";
        var headers = new HeaderDictionary { ["X-Abacatepay-Signature"] = ComputeHex(body, "test-webhook-secret") };

        var result = await sut.VerifyAndParseAsync(body, headers);

        Assert.True(result.IsValid);
        Assert.Equal(orderId, result.OrderId);
        Assert.Equal(PaymentAttemptStatus.Approved, result.Status);
    }

    [Fact]
    public async Task VerifyAndParseAsync_WithInvalidSignature_IsInvalid()
    {
        var sut = BuildSut(new FakeHttpMessageHandler());
        var body = $"{{\"data\":{{\"status\":\"PAID\",\"metadata\":{{\"externalId\":\"{Guid.NewGuid()}\"}}}}}}";
        var headers = new HeaderDictionary { ["X-Abacatepay-Signature"] = "not-the-right-signature" };

        var result = await sut.VerifyAndParseAsync(body, headers);

        Assert.False(result.IsValid);
    }

    [Fact]
    public async Task VerifyAndParseAsync_WithMissingSignatureHeader_IsInvalid()
    {
        var sut = BuildSut(new FakeHttpMessageHandler());
        var body = "{\"data\":{\"status\":\"PAID\"}}";

        var result = await sut.VerifyAndParseAsync(body, new HeaderDictionary());

        Assert.False(result.IsValid);
    }

    private static string ComputeHex(string payload, string secret)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    }
}
