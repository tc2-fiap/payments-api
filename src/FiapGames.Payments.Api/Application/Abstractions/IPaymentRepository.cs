using FiapGames.Payments.Api.Domain;
using FiapGames.Shared.Kernel.Pagination;

namespace FiapGames.Payments.Api.Application.Abstractions;

public interface IPaymentRepository
{
    Task<Payment?> GetByOrderIdAsync(Guid orderId, CancellationToken cancellationToken = default);

    Task<bool> ExistsForOrderAsync(Guid orderId, CancellationToken cancellationToken = default);

    Task<PagedResult<Payment>> GetAllAdminAsync(PagedRequest request, string? status, DateTime? from, DateTime? to, CancellationToken cancellationToken = default);

    // Processing payments whose next scheduled poll is due — the working
    // set for PaymentStatusPollingService's per-tick scan.
    Task<IReadOnlyList<Payment>> GetDuePollsAsync(DateTime nowUtc, CancellationToken cancellationToken = default);

    Task AddAsync(Payment payment, CancellationToken cancellationToken = default);

    Task<bool> SaveChangesAsync(CancellationToken cancellationToken = default);
}
