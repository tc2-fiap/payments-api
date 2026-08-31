using FiapGames.Payments.Api.Application.Abstractions;
using FiapGames.Payments.Api.Domain;
using FiapGames.Shared.Kernel.Pagination;
using Microsoft.EntityFrameworkCore;

namespace FiapGames.Payments.Api.Infrastructure.Persistence;

public sealed class PaymentRepository : IPaymentRepository
{
    private readonly PaymentsDbContext _context;

    public PaymentRepository(PaymentsDbContext context)
    {
        _context = context;
    }

    public Task<Payment?> GetByOrderIdAsync(Guid orderId, CancellationToken cancellationToken = default) =>
        _context.Payments.FirstOrDefaultAsync(p => p.OrderId == orderId, cancellationToken);

    public Task<bool> ExistsForOrderAsync(Guid orderId, CancellationToken cancellationToken = default) =>
        _context.Payments.AnyAsync(p => p.OrderId == orderId, cancellationToken);

    public async Task<IReadOnlyList<Payment>> GetDuePollsAsync(DateTime nowUtc, CancellationToken cancellationToken = default) =>
        await _context.Payments
            .Where(p => p.Status == PaymentAttemptStatus.Processing && p.NextPollAtUtc != null && p.NextPollAtUtc <= nowUtc)
            .ToListAsync(cancellationToken);

    public async Task<PagedResult<Payment>> GetAllAdminAsync(PagedRequest request, string? status, DateTime? from, DateTime? to, CancellationToken cancellationToken = default)
    {
        var query = _context.Payments.AsQueryable();

        if (!string.IsNullOrWhiteSpace(status))
            query = query.Where(p => p.Status.ToString() == status);
        if (from.HasValue)
            query = query.Where(p => p.ProcessedAtUtc >= from.Value);
        if (to.HasValue)
            query = query.Where(p => p.ProcessedAtUtc <= to.Value);

        query = query.OrderByDescending(p => p.ProcessedAtUtc);

        var totalCount = await query.LongCountAsync(cancellationToken);
        var items = await query.Skip(request.Skip).Take(request.PageSize ?? 10).ToListAsync(cancellationToken);

        return new PagedResult<Payment>(items, totalCount, request.Page ?? 1, request.PageSize ?? 10);
    }

    public Task AddAsync(Payment payment, CancellationToken cancellationToken = default)
    {
        _context.Payments.Add(payment);
        return Task.CompletedTask;
    }

    public async Task<bool> SaveChangesAsync(CancellationToken cancellationToken = default) =>
        await _context.SaveChangesAsync(cancellationToken) >= 0;
}
