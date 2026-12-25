using Lyntai.Storage;
using Lyntai.Storage.Postgres;
using Lyntai.Storage.Postgres.Migrations;
using Xunit;

namespace Lyntai.Tests.Storage;

/// <summary>Spins up one PostgreSQL (<see cref="ThrowawayPostgres"/>: a container, or a database on a server that is named) for the whole Postgres test collection, migrates it
/// once, and exposes a connection factory. If Docker isn't available the fixture reports
/// <see cref="Available"/> = false and every test SKIPS (<c>Skip.IfNot</c>, never an early return, which
/// would count as a pass) — so a box without Docker reports the leg as skipped rather than green.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly System.Collections.Concurrent.ConcurrentBag<string> _own = [];
    private ThrowawayPostgres? _database;

    public bool Available { get; private set; }
    public string? InitError { get; private set; }
    public string ConnectionString { get; private set; } = "";
    public IDbConnectionFactory Factory { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        // The catch covers CONTAINER startup only, on purpose. Wrapping MigrateUp too folds a broken
        // Postgres migration into the Docker-down skip: every Postgres test SKIPS instead of failing, at the
        // same skip count, so a Postgres-only migration (M202608152310 has no SQLite counterpart) could ship
        // broken behind a green run. Environment unavailability skips; a defect in OUR code throws, and xunit
        // fails the whole collection with it.
        try
        {
            _database = await ThrowawayPostgres.StartAsync();
            ConnectionString = _database.ConnectionString;
        }
        catch (Exception ex)
        {
            Available = false; // Docker unavailable / image pull failed → tests skip
            // The prefix is how `verify` tells a Postgres skip from a live-backend one (`_test-evidence.mjs`).
            InitError = $"Postgres/Docker unavailable: {ex.GetType().Name}: {ex.Message}";
            return;
        }

        MigrationRunnerService.MigrateUp(ConnectionString);
        Factory = new PostgresConnectionFactory(ConnectionString);
        Available = true;
    }

    /// <summary>The factory, or a SKIP when the container never started — for a test to call first.</summary>
    public IDbConnectionFactory Require()
    {
        Skip.IfNot(Available, InitError ?? "Postgres/Docker unavailable");
        return Factory;
    }

    /// <summary>Drops <paramref name="database"/>, which a test made beside this one, when the collection is over: a server that is named outlives it.</summary>
    public void Own(string database) => _own.Add(database);

    /// <summary>Empties <paramref name="tables"/>. Safe only because every Postgres suite shares the
    /// <c>postgres</c> collection and therefore runs serially.</summary>
    public async Task ClearAsync(params string[] tables)
    {
        using var conn = Factory.Open();
        foreach (var table in tables)
            await Dapper.SqlMapper.ExecuteAsync(conn, $"DELETE FROM {table}");
    }

    public async Task DisposeAsync()
    {
        if (_database is null) return;
        using (var conn = Available ? Factory.Open() : null)
            foreach (var database in _own)
                await Dapper.SqlMapper.ExecuteAsync(conn!, $"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)");
        await _database.DisposeAsync();
    }
}

[CollectionDefinition("postgres")]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>;
