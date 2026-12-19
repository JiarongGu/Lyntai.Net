using Dapper;
using FluentMigrator.Runner;
using FluentMigrator.Runner.Initialization;
using Lyntai.Memory;
using Lyntai.Storage;
using Lyntai.Storage.Postgres;
using Lyntai.Storage.Postgres.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Lyntai.Tests.Storage;

/// <summary><c>M202612200637_MemoryNonFiniteHeal</c> on Postgres, which holds a <c>NaN</c> as well as both infinities: each is
/// healed as <see cref="MemoryNonFiniteHealMigrationTests"/> heals SQLite's (<c>docs/DECISIONS.md</c> D413), and a finite row
/// is kept as it was. The run pauses just before it, seeds the rows, then finishes migrating.</summary>
[Collection("postgres")]
public sealed class PgMemoryNonFiniteHealMigrationTests(PostgresFixture pg)
{
    private const long BeforeHeal = 202611281851;

    [SkippableFact]
    public async Task Non_finite_weights_difficulties_and_stabilities_are_healed_and_finite_rows_kept()
    {
        pg.Require();
        var database = "lyntai_nonfinite_heal_" + Guid.NewGuid().ToString("N")[..12];
        await using (var admin = new NpgsqlConnection(pg.ConnectionString))
            await admin.ExecuteAsync($"CREATE DATABASE {database}");
        try
        {
            var cs = new NpgsqlConnectionStringBuilder(pg.ConnectionString) { Database = database, Pooling = false }.ToString();
            RunTo(cs, BeforeHeal);

            var bad = new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity };
            var nodes = new List<long>();
            long kept;
            await using (var conn = new NpgsqlConnection(cs))
            {
                const string node = """
                    INSERT INTO lyntai_memory_node (engine, task_key, scope, headline, content, content_hash, grade, created_at,
                        last_recalled_position, recall_count, stability, difficulty)
                    VALUES ('e', 't', 's', @content, @content, @content, 1, now(), 3, 0, @stability, @difficulty)
                    RETURNING id
                    """;
                for (var i = 0; i < bad.Length; i++)
                    nodes.Add(await conn.ExecuteScalarAsync<long>(node,
                        new { content = $"healed {i}", stability = bad[i], difficulty = bad[(i + 1) % bad.Length] }));
                kept = await conn.ExecuteScalarAsync<long>(node, new { content = "kept", stability = 0.000123, difficulty = 7.25 });

                for (var i = 0; i < bad.Length; i++)
                    await conn.ExecuteAsync("""
                        INSERT INTO lyntai_memory_edge (from_id, to_id, kind, weight, strengthened_position)
                        VALUES (@from, @kept, '', @weight, 2)
                        """, new { from = nodes[i], kept, weight = bad[i] });
                await conn.ExecuteAsync("""
                    INSERT INTO lyntai_memory_edge (from_id, to_id, kind, weight, strengthened_position) VALUES (@kept, @to, '', 2.5, 2)
                    """, new { kept, to = nodes[0] });

                const string review = """
                    INSERT INTO lyntai_memory_review (engine, node_id, batch_id, created_at, pre_age, pre_stability, pre_difficulty,
                        pre_strength, pre_strength_age, grade, post_stability, post_difficulty)
                    VALUES ('e', @node, '00000000-0000-0000-0000-000000000001', now(), 1, @pre, @preDifficulty, 0, 0, 3, @post, @postDifficulty)
                    """;
                for (var i = 0; i < bad.Length; i++)
                    await conn.ExecuteAsync(review, new { node = nodes[i], pre = bad[i], preDifficulty = bad[(i + 1) % bad.Length],
                        post = bad[(i + 2) % bad.Length], postDifficulty = bad[i] });
                await conn.ExecuteAsync(review, new { node = kept, pre = 4.5, preDifficulty = 6.5, post = 9.75, postDifficulty = 3.5 });
            }

            RunTo(cs, null);

            IMemoryGraphStore store = new PostgresMemoryGraphStore(new PostgresConnectionFactory(cs));
            foreach (var id in nodes)
            {
                var n = (await store.GetAsync("e", id))!;
                Assert.Equal((0d, 5d), (n.Stability, n.Difficulty));
            }
            var keptNode = (await store.GetAsync("e", kept))!;
            Assert.Equal((0.000123, 7.25), (keptNode.Stability, keptNode.Difficulty));

            await using (var check = new NpgsqlConnection(cs))
            {
                var weights = (await check.QueryAsync<(long From, double Weight)>(
                    "SELECT from_id AS \"From\", weight AS Weight FROM lyntai_memory_edge")).ToList();
                foreach (var id in nodes) Assert.Equal(1, weights.Single(w => w.From == id).Weight);
                Assert.Equal(2.5, weights.Single(w => w.From == kept).Weight);
            }

            var reviews = (await store.ReviewsAsync("e")).ToDictionary(r => r.NodeId);
            foreach (var id in nodes)
                Assert.Equal((0d, 5d, 0d, 5d), (reviews[id].PreStability, reviews[id].PreDifficulty, reviews[id].PostStability,
                    reviews[id].PostDifficulty));
            Assert.Equal((4.5, 6.5, 9.75, 3.5), (reviews[kept].PreStability, reviews[kept].PreDifficulty,
                reviews[kept].PostStability, reviews[kept].PostDifficulty));
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var admin = new NpgsqlConnection(pg.ConnectionString);
            await admin.ExecuteAsync($"DROP DATABASE IF EXISTS {database} WITH (FORCE)");
        }
    }

    // MigrationRunnerService's single All pass, but stopping at a version so a test can seed rows mid-history
    private static void RunTo(string connectionString, long? version)
    {
        var services = new ServiceCollection()
            .AddFluentMigratorCore()
            .ConfigureRunner(rb => rb
                .AddPostgres()
                .WithGlobalConnectionString(connectionString)
                .ScanIn(typeof(MigrationRunnerService).Assembly).For.All());
        services.Configure<RunnerOptions>(opt => opt.Tags = [StorageFeatures.AllTag]);
        using var provider = services.BuildServiceProvider(validateScopes: false);
        using var scope = provider.CreateScope();
        var runner = scope.ServiceProvider.GetRequiredService<IMigrationRunner>();
        if (version is long v) runner.MigrateUp(v); else runner.MigrateUp();
    }
}
