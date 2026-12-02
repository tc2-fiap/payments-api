using FiapGames.Payments.Api.Application.Abstractions;
using FiapGames.Payments.Api.Domain;
using FiapGames.Payments.Api.Infrastructure.Persistence;
using FiapGames.Payments.Tests.Fixtures;
using FiapGames.Shared.Kernel.Pagination;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FiapGames.Payments.Tests;

[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public class PaymentRepositoryIntegrationTests(PostgresFixture postgres)
{
    private static PaymentGatewayResult Result(PaymentAttemptStatus status, string provider = "simulated") =>
        new(provider, status, status == PaymentAttemptStatus.Processing ? "ref-" + Guid.NewGuid().ToString("N") : null,
            "{\"req\":1}", "{\"res\":1}",
            status == PaymentAttemptStatus.Processing ? "pix-copy-paste" : null,
            status == PaymentAttemptStatus.Processing ? "base64qr" : null);

    private async Task<Payment> Save(PaymentAttemptStatus status, DateTime? pollAt = null, string provider = "simulated")
    {
        var payment = new Payment(Guid.NewGuid(), Guid.NewGuid(), 42.5m, Result(status, provider), pollAt ?? DateTime.UtcNow.AddSeconds(-1));
        await using var db = postgres.NewContext();
        var repo = new PaymentRepository(db);
        await repo.AddAsync(payment);
        await repo.SaveChangesAsync();
        return payment;
    }

    [SkippableFact]
    public async Task Migrations_apply_from_scratch()
    {
        postgres.SkipIfUnavailable();
        await using var db = postgres.NewContext();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    [SkippableFact]
    public async Task A_payment_round_trips_with_gateway_payloads_and_pix_fields()
    {
        postgres.SkipIfUnavailable();
        var saved = await Save(PaymentAttemptStatus.Processing, provider: "abacatepay");

        await using var db = postgres.NewContext();
        var repo = new PaymentRepository(db);
        var loaded = (await repo.GetByOrderIdAsync(saved.OrderId))!;

        Assert.True(await repo.ExistsForOrderAsync(saved.OrderId));
        Assert.False(await repo.ExistsForOrderAsync(Guid.NewGuid()));
        Assert.Equal(PaymentAttemptStatus.Processing, loaded.Status);
        Assert.Equal("abacatepay", loaded.Gateway);
        Assert.Equal("pix-copy-paste", loaded.PixCopyPasteCode);
        Assert.Equal("base64qr", loaded.PixQrCodeBase64);
        Assert.Equal(42.5m, loaded.Price);
        Assert.NotNull(loaded.NextPollAtUtc);
    }

    [SkippableFact]
    public async Task Only_due_processing_payments_are_returned_for_polling()
    {
        postgres.SkipIfUnavailable();
        var due = await Save(PaymentAttemptStatus.Processing, DateTime.UtcNow.AddMinutes(-1));
        var later = await Save(PaymentAttemptStatus.Processing, DateTime.UtcNow.AddHours(1));
        var settled = await Save(PaymentAttemptStatus.Approved);

        await using var db = postgres.NewContext();
        var ids = (await new PaymentRepository(db).GetDuePollsAsync(DateTime.UtcNow)).Select(p => p.OrderId).ToList();

        Assert.Contains(due.OrderId, ids);
        Assert.DoesNotContain(later.OrderId, ids);
        Assert.DoesNotContain(settled.OrderId, ids);
    }

    [SkippableFact]
    public async Task Finalizing_and_rescheduling_are_persisted_and_finalizing_twice_is_a_no_op()
    {
        postgres.SkipIfUnavailable();
        var saved = await Save(PaymentAttemptStatus.Processing);

        await using (var db = postgres.NewContext())
        {
            var repo = new PaymentRepository(db);
            var loaded = (await repo.GetByOrderIdAsync(saved.OrderId))!;
            loaded.ScheduleNextPoll(DateTime.UtcNow.AddSeconds(30));
            Assert.True(loaded.Finalize(PaymentAttemptStatus.Approved, "{\"paid\":true}"));
            Assert.False(loaded.Finalize(PaymentAttemptStatus.Rejected, "{}"));
            await repo.SaveChangesAsync();
        }

        await using var check = postgres.NewContext();
        var again = (await new PaymentRepository(check).GetByOrderIdAsync(saved.OrderId))!;
        Assert.Equal(PaymentAttemptStatus.Approved, again.Status);
        Assert.Equal(1, again.PollAttempts);
        Assert.Null(again.NextPollAtUtc);
        Assert.Equal("{\"paid\":true}", again.ResponsePayload);
    }

    [SkippableFact]
    public async Task Admin_listing_filters_by_status_and_period()
    {
        postgres.SkipIfUnavailable();
        await Save(PaymentAttemptStatus.Rejected);

        await using var db = postgres.NewContext();
        var repo = new PaymentRepository(db);
        var rejected = await repo.GetAllAdminAsync(new PagedRequest(), "Rejected", DateTime.UtcNow.AddMinutes(-5), DateTime.UtcNow.AddMinutes(5));

        Assert.True(rejected.TotalCount >= 1);
        Assert.All(rejected.Items, p => Assert.Equal(PaymentAttemptStatus.Rejected, p.Status));
        Assert.Equal(0, (await repo.GetAllAdminAsync(new PagedRequest(), null, DateTime.UtcNow.AddDays(1), null)).TotalCount);
    }

    [SkippableFact]
    public async Task The_database_allows_one_payment_row_per_order()
    {
        postgres.SkipIfUnavailable();
        var first = await Save(PaymentAttemptStatus.Approved);
        var duplicate = new Payment(first.OrderId, Guid.NewGuid(), 1m, Result(PaymentAttemptStatus.Approved), DateTime.UtcNow);

        await using var db = postgres.NewContext();
        var repo = new PaymentRepository(db);
        await repo.AddAsync(duplicate);
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => repo.SaveChangesAsync());

        Assert.Equal("23505", (ex.InnerException as PostgresException)?.SqlState);
    }
}
