namespace FiapGames.Payments.Api.Application.Dtos;

public sealed record PaymentResponse(
    Guid Id,
    Guid OrderId,
    Guid UserId,
    Guid GameId,
    decimal Price,
    string Status,
    string Gateway,
    string RequestPayload,
    string ResponsePayload,
    DateTime ProcessedAtUtc)
{
    public static PaymentResponse FromDomain(Domain.Payment payment) => new(
        payment.Id,
        payment.OrderId,
        payment.UserId,
        payment.GameId,
        payment.Price,
        payment.Status.ToString(),
        payment.Gateway,
        payment.RequestPayload,
        payment.ResponsePayload,
        payment.ProcessedAtUtc);
}
