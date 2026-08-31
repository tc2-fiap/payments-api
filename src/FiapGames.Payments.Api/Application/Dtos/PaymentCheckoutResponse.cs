namespace FiapGames.Payments.Api.Application.Dtos;

// A narrower, player-facing view of a Payment — unlike the admin-only
// PaymentResponse, this never exposes the raw gateway request/response
// payloads. See notes.md 40.
public sealed record PaymentCheckoutResponse(
    string Status,
    string Gateway,
    decimal Price,
    string? PixCopyPasteCode,
    string? PixQrCodeBase64)
{
    public static PaymentCheckoutResponse FromDomain(Domain.Payment payment) => new(
        payment.Status.ToString(),
        payment.Gateway,
        payment.Price,
        payment.PixCopyPasteCode,
        payment.PixQrCodeBase64);
}
