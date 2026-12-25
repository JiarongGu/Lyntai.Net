using Dapper;
using FluentMigrator.Runner;
using FluentMigrator.Runner.Initialization;
using Lyntai.Storage;
using Lyntai.Storage.Postgres.Migrations;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Lyntai.Tests.Storage;

/// <summary><c>M202612250725_MemoryEdgeKindNames</c>: a link drawn before the kinds were named takes today's name, a pair that has both keeps
/// the one it has under today's, and every other kind stays as it is. Each seeds the schema before it and finishes migrating.</summary>
public sealed class MemoryEdgeKindNamesMigrationTests : IDisposable
{
    internal const long Before = 202612240257;

    internal const string Seed = """
        INSERT INTO lyntai_memory_node (engine, task_key, scope, headline, content, content_hash, grade, created_at, last_recalled_position, recall_count, stability)
        VALUES ('e', 't', 's', 'a', 'a', 'a', 1, '2026-01-01T00:00:00Z', 1, 0, 1), ('e', 't', 's', 'b', 'b', 'b', 1, '2026-01-01T00:00:00Z', 2, 0, 1);
        INSERT INTO lyntai_memory_edge (from_id, to_id, kind, weight, strengthened_position)
        VALUES (1, 2, 'similar', 5, 1), (1, 2, 'resembles', 1, 2), (2, 1, 'similar', 3, 1), (1, 2, 'subject', 2, 1), (1, 2, '', 7, 1), (1, 2, 'corrects', 4, 1);
        """;

    internal const string Read = "SELECT from_id AS \"From\", kind AS Kind, CAST(weight AS DOUBLE PRECISION) AS Weight FROM lyntai_memory_edge ORDER BY 1, 3";

    internal static readonly (long, string, double)[] After =
        [(1, "resembles", 1), (1, "shares-subject", 2), (1, "corrects", 4), (1, "", 7), (2, "resembles", 3)];

    private readonly TempDbPath _path = new("edge-kinds");

    public void Dispose() => _path.Dispose();

    [Fact]
    public void Old_names_become_todays_on_sqlite()
    {
        var connectionString = new SqliteConnectionStringBuilder { DataSource = _path.Path }.ToString();
        MemoryAgePrimitivesBackfillTests.SeedPragmas(connectionString);
        MemoryAgePrimitivesBackfillTests.RunTo(connectionString, Before);
        using var conn = new SqliteConnection(connectionString);
        conn.Execute(Seed);

        MemoryAgePrimitivesBackfillTests.RunTo(connectionString, null);

        Assert.Equal(After, conn.Query<(long, string, double)>(Read));
    }
}

/// <summary>The same on Postgres.</summary>
[Collection("postgres")]
public sealed class PgMemoryEdgeKindNamesMigrationTests(PostgresFixture pg)
{
    [SkippableFact]
    public async Task Old_names_become_todays_on_postgres()
    {
        pg.Require();
        var database = "lyntai_edge_kinds_" + Guid.NewGuid().ToString("N")[..12];
        await using var admin = new NpgsqlConnection(pg.ConnectionString);
        await admin.ExecuteAsync($"CREATE DATABASE {database}");
        try
        {
            var cs = new NpgsqlConnectionStringBuilder(pg.ConnectionString) { Database = database, Pooling = false }.ToString();
            RunTo(cs, MemoryEdgeKindNamesMigrationTests.Before);
            await using var conn = new NpgsqlConnection(cs);
            await conn.ExecuteAsync(MemoryEdgeKindNamesMigrationTests.Seed);

            RunTo(cs, null);

            Assert.Equal(MemoryEdgeKindNamesMigrationTests.After, await conn.QueryAsync<(long, string, double)>(MemoryEdgeKindNamesMigrationTests.Read));
        }
        finally
        {
            await admin.ExecuteAsync($"DROP DATABASE {database} WITH (FORCE)");
        }
    }

    private static void RunTo(string connectionString, long? version)
    {
        var services = new ServiceCollection().AddFluentMigratorCore().ConfigureRunner(rb => rb.AddPostgres()
            .WithGlobalConnectionString(connectionString).ScanIn(typeof(MigrationRunnerService).Assembly).For.All());
        services.Configure<RunnerOptions>(o => o.Tags = [StorageFeatures.AllTag]);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var runner = scope.ServiceProvider.GetRequiredService<IMigrationRunner>();
        if (version is { } v) runner.MigrateUp(v); else runner.MigrateUp();
    }
}
