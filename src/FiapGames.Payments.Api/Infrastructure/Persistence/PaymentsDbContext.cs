using FiapGames.Payments.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace FiapGames.Payments.Api.Infrastructure.Persistence;

public sealed class PaymentsDbContext : DbContext
{
    public const string Schema = "payments";

    public DbSet<Payment> Payments => Set<Payment>();

    public PaymentsDbContext(DbContextOptions<PaymentsDbContext> options) : base(options) { }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<Payment>(builder =>
        {
            builder.ToTable("payments");
            builder.HasKey(p => p.Id);
            builder.Property(p => p.Price).HasColumnType("numeric(10,2)");
            builder.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
            builder.Property(p => p.Gateway).IsRequired().HasMaxLength(50);
            builder.Property(p => p.ExternalReference).HasMaxLength(200);
            builder.Property(p => p.RequestPayload).IsRequired();
            builder.Property(p => p.ResponsePayload).IsRequired();
            builder.Property(p => p.PixCopyPasteCode);
            builder.Property(p => p.PixQrCodeBase64);
            builder.HasIndex(p => p.OrderId).IsUnique();
            // The poller's per-tick scan filters on Status + NextPollAtUtc —
            // see IPaymentRepository.GetDuePollsAsync.
            builder.HasIndex(p => new { p.Status, p.NextPollAtUtc });
        });
    }
}
