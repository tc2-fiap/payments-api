using DotNet.Testcontainers.Builders;
using FiapGames.Payments.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;

namespace FiapGames.Payments.Tests.Fixtures;

/// <summary>
/// A real Postgres for the integration tests, started once per test collection. The in-memory EF provider and SQLite cannot
/// reproduce what these tests are about (the partial unique index on order_items, the outbox tables, the hand-written
/// migrations), so the database is the real one. Without Docker the tests are skipped with a message, never silently passed.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private PostgreSqlContainer? _container;

    public string? UnavailableReason { get; private set; }

    public string Host => _container!.Hostname;

    public int Port => _container!.GetMappedPublicPort(5432);

    public string ConnectionString => _container?.GetConnectionString() ?? throw new InvalidOperationException(UnavailableReason);

    public async Task InitializeAsync()
    {
        try
        {
            _container = new PostgreSqlBuilder().WithImage("postgres:16-alpine").Build();
            await _container.StartAsync();

            // Every migration, from an empty database, exactly as the service does at startup.
            await using var db = NewContext();
            await db.Database.MigrateAsync();
        }
        catch (Exception ex)
        {
            UnavailableReason = "Docker/Postgres is not available for the integration tests: " + ex.Message;
        }
    }

    public PaymentsDbContext NewContext() =>
        new(new DbContextOptionsBuilder<PaymentsDbContext>().UseNpgsql(ConnectionString).Options);

    public async Task DisposeAsync()
    {
        if (_container is not null)
            await _container.DisposeAsync();
    }

    public void SkipIfUnavailable() => Skip.If(UnavailableReason is not null, UnavailableReason);
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
