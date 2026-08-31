using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FiapGames.Payments.Api.Application.Abstractions;
using Microsoft.Extensions.Options;

namespace FiapGames.Payments.Api.Infrastructure.Gateways;

public sealed class MercadoPagoOptions
{
    public const string SectionName = "MercadoPago";

    public string BaseUrl { get; set; } = "https://api.mercadopago.com/";

    public string? AccessToken { get; set; }

    // Only meaningful once the (currently dormant) webhook path is put
    // behind a real public Ingress. See notes.md 38.
    public string? WebhookSecret { get; set; }
}

// Real Mercado Pago integration — the classic Payments API
// (payment_method_id: pix), sandbox mode only (notes.md 5). Deliberately
// NOT the newer Checkout API / Orders product — that has its own,
// incompatible status vocabulary and this project doesn't use it.
// Routes verified for this plan: POST /v1/payments (create),
// POST /v1/payments/{id}/sandbox/simulate (dev-mode approval trigger),
// GET /v1/payments/{id} (status poll).
public sealed class MercadoPagoGateway : IPaymentGateway, IPaymentStatusChecker, IPaymentWebhookHandler
{
    public const string ProviderName = "mercadopago";

    private readonly HttpClient _httpClient;
    private readonly MercadoPagoOptions _options;
    private readonly ILogger<MercadoPagoGateway> _logger;

    public string Provider => ProviderName;

    public MercadoPagoGateway(HttpClient httpClient, IOptions<MercadoPagoOptions> options, ILogger<MercadoPagoGateway> logger)
    {
        _httpClient = httpClient;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<PaymentGatewayResult> ChargeAsync(Guid orderId, decimal price, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_options.AccessToken))
            throw new PaymentGatewayUnavailableException(Provider, "no access token configured");

        var createRequest = new
        {
            transaction_amount = price,
            description = $"FIAP Games order {orderId}",
            payment_method_id = "pix",
            payer = new { email = "comprador_teste@email.com" },
            metadata = new { external_id = orderId.ToString() }
        };
        var requestPayload = JsonSerializer.Serialize(createRequest);

        HttpResponseMessage createResponse;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "v1/payments")
            {
                Content = JsonContent.Create(createRequest)
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.AccessToken);
            // A fresh key per attempt — Mercado Pago's idempotency
            // semantics are its own concept, distinct from our OrderId
            // idempotency (instructions.md/notes.md 8), so reusing OrderId
            // here would conflate the two.
            request.Headers.Add("X-Idempotency-Key", Guid.NewGuid().ToString());
            createResponse = await _httpClient.SendAsync(request, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new PaymentGatewayUnavailableException(Provider, "create-payment call failed", ex);
        }

        var createResponseBody = await createResponse.Content.ReadAsStringAsync(cancellationToken);
        if (!createResponse.IsSuccessStatusCode)
            throw new PaymentGatewayUnavailableException(Provider, $"create-payment returned {(int)createResponse.StatusCode}");

        var paymentId = ExtractStringField(createResponseBody, "id") ?? ExtractNumericFieldAsString(createResponseBody, "id");
        if (paymentId is null)
            throw new PaymentGatewayUnavailableException(Provider, "create-payment response had no id");

        // Sandbox-only trigger, fired immediately so the cascade stays
        // autonomous. If it fails, the charge still stands and settles
        // via the poller's max-attempts timeout.
        await TrySimulateApprovalAsync(paymentId, cancellationToken);

        var pixCopyPasteCode = ExtractPixTransactionDataField(createResponseBody, "qr_code");
        var pixQrCodeBase64 = ExtractPixTransactionDataField(createResponseBody, "qr_code_base64");

        return new PaymentGatewayResult(Provider, PaymentAttemptStatus.Processing, paymentId, requestPayload, createResponseBody, pixCopyPasteCode, pixQrCodeBase64);
    }

    public async Task<PaymentStatusCheckResult> CheckStatusAsync(string externalReference, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"v1/payments/{Uri.EscapeDataString(externalReference)}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.AccessToken);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        response.EnsureSuccessStatusCode();

        var status = ExtractStringField(body, "status") ?? "pending";
        return new PaymentStatusCheckResult(MapStatus(status), body);
    }

    public Task<WebhookVerificationResult> VerifyAndParseAsync(string rawBody, IHeaderDictionary headers, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_options.WebhookSecret) || !IsSignatureValid(rawBody, headers))
            return Task.FromResult(new WebhookVerificationResult(false, null, null, rawBody));

        using var document = JsonDocument.Parse(rawBody);
        var root = document.RootElement;

        Guid? orderId = null;
        if (root.TryGetProperty("metadata", out var metadata) &&
            metadata.TryGetProperty("external_id", out var externalId) &&
            Guid.TryParse(externalId.GetString(), out var parsed))
        {
            orderId = parsed;
        }

        var status = root.TryGetProperty("status", out var statusElement) ? statusElement.GetString() : null;
        var mappedStatus = status is null ? (PaymentAttemptStatus?)null : MapStatus(status);

        return Task.FromResult(new WebhookVerificationResult(orderId is not null, orderId, mappedStatus, rawBody));
    }

    private bool IsSignatureValid(string rawBody, IHeaderDictionary headers)
    {
        // Mercado Pago's x-signature is a "ts=...,v1=..." composite over a
        // manifest string, not a bare HMAC of the raw body — the exact
        // manifest format needs verifying against live docs before this
        // dormant path is ever put behind a real Ingress (see notes.md 38
        // follow-up). This computes the same HMAC-SHA256-over-raw-body
        // shape as AbacatePayGateway as a structural placeholder.
        if (!headers.TryGetValue("x-signature", out var provided) || provided.Count == 0)
            return false;

        var computed = ComputeHmac(rawBody, _options.WebhookSecret!);
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(computed), Encoding.UTF8.GetBytes(provided[0] ?? string.Empty));
    }

    private async Task TrySimulateApprovalAsync(string paymentId, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"v1/payments/{Uri.EscapeDataString(paymentId)}/sandbox/simulate")
            {
                Content = JsonContent.Create(new { status = "approved" })
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.AccessToken);
            using var response = await _httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
                _logger.LogWarning("Mercado Pago sandbox/simulate for {PaymentId} returned {StatusCode}", paymentId, response.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "Mercado Pago sandbox/simulate call failed for {PaymentId} — will settle via polling timeout if it never resolves", paymentId);
        }
    }

    private static string? ExtractStringField(string json, string fieldName)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.TryGetProperty(fieldName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static string? ExtractNumericFieldAsString(string json, string fieldName)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.TryGetProperty(fieldName, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetRawText()
            : null;
    }

    // The classic Payments API nests a Pix charge's QR data under
    // point_of_interaction.transaction_data.{qr_code,qr_code_base64} —
    // unlike AbacatePay's routes, this exact shape has not been verified
    // against a live sandbox response (notes.md 38's own caveat about this
    // gateway's structural pieces applies here too). Defensive at every
    // level so a shape mismatch degrades to "no QR" rather than throwing.
    private static string? ExtractPixTransactionDataField(string json, string fieldName)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("point_of_interaction", out var poi))
            return null;
        if (!poi.TryGetProperty("transaction_data", out var transactionData))
            return null;

        return transactionData.TryGetProperty(fieldName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static PaymentAttemptStatus MapStatus(string providerStatus) => providerStatus.ToLowerInvariant() switch
    {
        "approved" => PaymentAttemptStatus.Approved,
        "rejected" or "cancelled" or "refunded" or "in_mediation" => PaymentAttemptStatus.Rejected,
        _ => PaymentAttemptStatus.Processing // pending, in_process, and anything unrecognized
    };

    private static string ComputeHmac(string payload, string secret)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
