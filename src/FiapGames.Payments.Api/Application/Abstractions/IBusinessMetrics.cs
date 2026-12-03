using FiapGames.Contracts;

namespace FiapGames.Payments.Api.Application.Abstractions;

/// <summary>
/// What the service counts for the "business" Grafana dashboard. The labels are a closed set (never an order id or a user id),
/// so the number of time series stays fixed. The Prometheus implementation lives in Infrastructure.
/// </summary>
public interface IBusinessMetrics
{
    /// <summary>One call per <c>PaymentProcessedEvent</c> published: the gateway that produced the outcome and the contract status.</summary>
    void PaymentFinalized(string gateway, PaymentStatus status);

    /// <summary>One call per gateway charge attempt: it answered (success) or was unavailable (error and the chain moves on).</summary>
    void PaymentGatewayAttempt(string gateway, bool success);
}
