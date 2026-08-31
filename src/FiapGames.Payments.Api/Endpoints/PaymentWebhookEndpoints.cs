using FiapGames.Payments.Api.Application.Abstractions;
using FiapGames.Payments.Api.Application.Services;

namespace FiapGames.Payments.Api.Endpoints;

// Built and fully wired, but nothing in this project's local topology can
// reach it — no public Ingress/tunnel is configured. Scoped for a future
// production deployment; PaymentStatusPollingService is the active
// confirmation path for this pass. See notes.md 3, 38 and
// instructions.md §5.2. Unauthenticated by design — trust comes from the
// provider's own signature, verified inside IPaymentWebhookHandler, not
// from our JWT (an external provider can never hold one).
public static class PaymentWebhookEndpoints
{
    public static IEndpointRouteBuilder MapPaymentWebhookEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/payments/webhooks/{provider}", async (
            string provider,
            HttpContext httpContext,
            PaymentFinalizationService finalizer,
            CancellationToken cancellationToken) =>
        {
            var handler = httpContext.RequestServices.GetKeyedService<IPaymentWebhookHandler>(provider);
            if (handler is null)
                return Results.NotFound();

            using var reader = new StreamReader(httpContext.Request.Body);
            var rawBody = await reader.ReadToEndAsync(cancellationToken);

            var verification = await handler.VerifyAndParseAsync(rawBody, httpContext.Request.Headers, cancellationToken);
            if (!verification.IsValid || verification.OrderId is null || verification.Status is null)
                return Results.Unauthorized();

            await finalizer.FinalizeAsync(verification.OrderId.Value, verification.Status.Value, verification.ResponsePayload, cancellationToken);
            return Results.Ok();
        })
        .WithTags("Payments")
        .AllowAnonymous();

        return endpoints;
    }
}
