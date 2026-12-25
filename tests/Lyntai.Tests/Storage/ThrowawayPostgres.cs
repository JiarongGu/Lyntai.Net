using Npgsql;
using Testcontainers.PostgreSql;

namespace Lyntai.Tests.Storage;

/// <summary>An empty PostgreSQL database that goes away again: a container of its own, or, where <c>LYNTAI_TEST_POSTGRES</c> names a server (an
/// Npgsql connection string whose user may create databases and extensions), a new database there. Nothing else on that server is touched.</summary>
public sealed class ThrowawayPostgres : IAsyncDisposable
{
    private readonly PostgreSqlContainer? _container;
    private readonly string? _server;
    private readonly string? _database;

    private ThrowawayPostgres(string connectionString, PostgreSqlContainer? container, string? server, string? database) =>
        (ConnectionString, _container, _server, _database) = (connectionString, container, server, database);

    public string ConnectionString { get; }

    public static async Task<ThrowawayPostgres> StartAsync()
    {
        if (Environment.GetEnvironmentVariable("LYNTAI_TEST_POSTGRES") is not { Length: > 0 } server)
        {
            // pgvector image (a superset of postgres:16) so the PostgresVectorStore's lazy
            // `CREATE EXTENSION vector` works; every other Postgres test runs against it unchanged.
            var container = new PostgreSqlBuilder("pgvector/pgvector:pg16").Build();
            await container.StartAsync();
            return new(container.GetConnectionString(), container, null, null);
        }
        var name = $"lyntai_test_{Guid.NewGuid():N}";
        await RunAsync(server, $"CREATE DATABASE {name}");
        return new(new NpgsqlConnectionStringBuilder(server) { Database = name, PersistSecurityInfo = true }.ConnectionString, null, server, name);
    }

    private static async Task RunAsync(string server, string sql)
    {
        await using var source = NpgsqlDataSource.Create(server);
        await using var command = source.CreateCommand(sql);
        command.CommandTimeout = 300;   // making and dropping one waits for the disk, which other tests are using
        await command.ExecuteNonQueryAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null) await _container.DisposeAsync();
        if (_database is not null) await RunAsync(_server!, $"DROP DATABASE IF EXISTS {_database} WITH (FORCE)");
    }
}
