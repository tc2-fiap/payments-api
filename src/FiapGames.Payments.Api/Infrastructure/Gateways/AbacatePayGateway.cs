using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FiapGames.Payments.Api.Application.Abstractions;
using Microsoft.Extensions.Options;

namespace FiapGames.Payments.Api.Infrastructure.Gateways;

public sealed class AbacatePayOptions
{
    public const string SectionName = "AbacatePay";

    public string BaseUrl { get; set; } = "https://api.abacatepay.com/v1/";

    public string? ApiKey { get; set; }

    // Only meaningful once the (currently dormant) webhook path is put
    // behind a real public Ingress. See notes.md 38.
    public string? WebhookSecret { get; set; }
}

// Real AbacatePay Pix QR Code integration, dev mode only (notes.md 5).
// Routes verified against https://docs.abacatepay.com/ for this plan —
// docs/features/payment-gateway-simulate.md's original URL was flagged as
// reconstructed/unverified; these are the confirmed ones. Live sandbox
// testing (real API key, watching a poll actually observe PENDING->PAID)
// is explicit follow-up, not covered by this pass's tests.
//
// Implements all three gateway-side interfaces: IPaymentGateway (charge),
// IPaymentStatusChecker (the active polling path), and
// IPaymentWebhookHandler (built, scoped for later — see that interface's
// doc comment).
public sealed class AbacatePayGateway : IPaymentGateway, IPaymentStatusChecker, IPaymentWebhookHandler
{
    public const string ProviderName = "abacatepay";

    private readonly HttpClient _httpClient;
    private readonly AbacatePayOptions _options;
    private readonly ILogger<AbacatePayGateway> _logger;

    public string Provider => ProviderName;

    public AbacatePayGateway(HttpClient httpClient, IOptions<AbacatePayOptions> options, ILogger<AbacatePayGateway> logger)
    {
        _httpClient = httpClient;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<PaymentGatewayResult> ChargeAsync(Guid orderId, decimal price, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_options.ApiKey))
            throw new PaymentGatewayUnavailableException(Provider, "no API key configured");

        // AbacatePay's amount is in cents (integer), not a decimal.
        var amountCents = (int)decimal.Round(price * 100m, 0);
        var createRequest = new
        {
            amount = amountCents,
            expiresIn = 3600,
            description = $"FIAP Games order {orderId}",
            metadata = new { externalId = orderId.ToString() }
        };
        var requestPayload = JsonSerializer.Serialize(createRequest);

        HttpResponseMessage createResponse;
        try
        {
            using var request = BuildRequest(HttpMethod.Post, "pixQrCode/create");
            request.Content = JsonContent.Create(createRequest);
            createResponse = await _httpClient.SendAsync(request, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new PaymentGatewayUnavailableException(Provider, "create-charge call failed", ex);
        }

        var createResponseBody = await createResponse.Content.ReadAsStringAsync(cancellationToken);
        if (!createResponse.IsSuccessStatusCode)
            throw new PaymentGatewayUnavailableException(Provider, $"create-charge returned {(int)createResponse.StatusCode}");

        var pixQrCodeId = ExtractDataField(createResponseBody, "id");
        if (pixQrCodeId is null)
            throw new PaymentGatewayUnavailableException(Provider, "create-charge response had no data.id");

        // Dev-mode-only trigger, fired immediately so the cascade stays
        // autonomous — nobody has to open the checkout page and click
        // "Simular Pagamento" by hand (same no-human-in-the-loop rationale
        // as notes.md 7). If this call itself fails, the charge still
        // stands: it just sits PENDING until the poller's max-attempts
        // timeout settles it, rather than the whole charge failing.
        await TrySimulatePaymentAsync(pixQrCodeId, cancellationToken);

        var pixCopyPasteCode = ExtractDataField(createResponseBody, "brCode");
        var pixQrCodeBase64 = ExtractDataField(createResponseBody, "brCodeBase64");

        return new PaymentGatewayResult(Provider, PaymentAttemptStatus.Processing, pixQrCodeId, requestPayload, createResponseBody, pixCopyPasteCode, pixQrCodeBase64);
    }

    public async Task<PaymentStatusCheckResult> CheckStatusAsync(string externalReference, CancellationToken cancellationToken = default)
    {
        using var request = BuildRequest(HttpMethod.Get, $"pixQrCode/check?id={Uri.EscapeDataString(externalReference)}");
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        response.EnsureSuccessStatusCode();

        var status = ExtractDataField(body, "status") ?? "PENDING";
        return new PaymentStatusCheckResult(MapStatus(status), body);
    }

    public Task<WebhookVerificationResult> VerifyAndParseAsync(string rawBody, IHeaderDictionary headers, CancellationToken cancellationToken = default)
    {
        // instructions.md §5.2: "the one piece of genuine production
        // security work in the project — do not skip it." Still true
        // whenever this dormant path is actually put behind a public
        // Ingress; local runs never reach this method today.
        if (string.IsNullOrWhiteSpace(_options.WebhookSecret) || !IsSignatureValid(rawBody, headers))
            return Task.FromResult(new WebhookVerificationResult(false, null, null, rawBody));

        using var document = JsonDocument.Parse(rawBody);
        var root = document.RootElement.TryGetProperty("data", out var data) ? data : document.RootElement;

        Guid? orderId = null;
        if (root.TryGetProperty("metadata", out var metadata) &&
            metadata.TryGetProperty("externalId", out var externalId) &&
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
        if (!headers.TryGetValue("X-Abacatepay-Signature", out var provided) || provided.Count == 0)
            return false;

        var computed = ComputeHmac(rawBody, _options.WebhookSecret!);
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(computed), Encoding.UTF8.GetBytes(provided[0] ?? string.Empty));
    }

    private async Task TrySimulatePaymentAsync(string pixQrCodeId, CancellationToken cancellationToken)
    {
        try
        {
            using var request = BuildRequest(HttpMethod.Post, $"pixQrCode/simulate-payment?id={Uri.EscapeDataString(pixQrCodeId)}");
            request.Content = JsonContent.Create(new { metadata = new { } });
            using var response = await _httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
                _logger.LogWarning("AbacatePay simulate-payment for {PixQrCodeId} returned {StatusCode}", pixQrCodeId, response.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "AbacatePay simulate-payment call failed for {PixQrCodeId} — will settle via polling timeout if it never resolves", pixQrCodeId);
        }
    }

    private HttpRequestMessage BuildRequest(HttpMethod method, string relativePath)
    {
        var request = new HttpRequestMessage(method, relativePath);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);
        return request;
    }

    private static string? ExtractDataField(string json, string fieldName)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement.TryGetProperty("data", out var data) ? data : document.RootElement;
        return root.TryGetProperty(fieldName, out var value) ? value.GetString() : null;
    }

    private static PaymentAttemptStatus MapStatus(string providerStatus) => providerStatus.ToUpperInvariant() switch
    {
        "PAID" => PaymentAttemptStatus.Approved,
        "EXPIRED" or "CANCELLED" or "REFUNDED" => PaymentAttemptStatus.Rejected,
        _ => PaymentAttemptStatus.Processing // PENDING and anything unrecognized
    };

    private static string ComputeHmac(string payload, string secret)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
