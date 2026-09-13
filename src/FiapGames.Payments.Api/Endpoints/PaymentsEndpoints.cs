using System.Security.Claims;
using FiapGames.Payments.Api.Application.Abstractions;
using FiapGames.Payments.Api.Application.Dtos;
using FiapGames.Shared.Infrastructure.Extensions;
using FiapGames.Shared.Kernel.Pagination;
using FiapGames.Shared.Kernel.Results;

namespace FiapGames.Payments.Api.Endpoints;

public static class PaymentsEndpoints
{
    public static IEndpointRouteBuilder MapPaymentsEndpoints(this IEndpointRouteBuilder endpoints, Func<IResult> getVersion)
    {
        var group = endpoints.MapGroup("/api/payments")
            .WithTags("Payments")
            .RequireAuthorization(p => p.RequireRole("Admin"));

        group.MapGet("/admin", async (
            [AsParameters] PagedRequest request,
            string? status,
            DateTime? from,
            DateTime? to,
            IPaymentRepository repository,
            CancellationToken cancellationToken) =>
        {
            var paged = await repository.GetAllAdminAsync(request, status, from, to, cancellationToken);
            var items = paged.Items.Select(PaymentResponse.FromDomain).ToList();
            return Results.Ok(new PagedResult<PaymentResponse>(items, paged.TotalCount, paged.Page, paged.PageSize));
        });

        group.MapGet("/{orderId:guid}", async (Guid orderId, IPaymentRepository repository, CancellationToken cancellationToken) =>
        {
            var payment = await repository.GetByOrderIdAsync(orderId, cancellationToken);
            if (payment is null)
                return Result.Failure<PaymentResponse>(Error.NotFound($"No payment found for order '{orderId}'.")).ToHttpResult();

            return Result.Success(PaymentResponse.FromDomain(payment)).ToHttpResult();
        });

        // Admin-dashboard-facing twin of the bare /version (see Program.cs):
        // same handler, reached via the Ingress like any other route in
        // this group — already Admin-gated at the group level (line 16),
        // no extra role check needed.
        group.MapGet("/version", getVersion);

        // Player-facing — any authenticated user, ownership enforced below,
        // not a role. Its own group since the admin group above is
        // role-gated at the group level. See notes.md 40.
        var checkoutGroup = endpoints.MapGroup("/api/payments/checkout")
            .WithTags("Payments")
            .RequireAuthorization();

        checkoutGroup.MapGet("/{orderId:guid}", async (Guid orderId, HttpContext httpContext, IPaymentRepository repository, CancellationToken cancellationToken) =>
        {
            var userId = GetUserId(httpContext.User);
            var payment = await repository.GetByOrderIdAsync(orderId, cancellationToken);
            if (payment is null || payment.UserId != userId)
                return Result.Failure<PaymentCheckoutResponse>(Error.NotFound($"No payment found for order '{orderId}'.")).ToHttpResult();

            return Result.Success(PaymentCheckoutResponse.FromDomain(payment)).ToHttpResult();
        });

        return endpoints;
    }

    private static Guid GetUserId(ClaimsPrincipal user)
    {
        var sub = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub");
        return Guid.Parse(sub!);
    }
}
