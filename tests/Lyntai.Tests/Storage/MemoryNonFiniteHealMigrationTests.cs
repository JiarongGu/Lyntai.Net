using Dapper;
using Lyntai.Memory;
using Lyntai.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace Lyntai.Tests.Storage;

/// <summary><c>M202612200637_MemoryNonFiniteHeal</c> heals, once, the non-finite numbers a SQLite graph store wrote before the
/// stores read them as none (<c>docs/DECISIONS.md</c> D413): an edge weight to 1 and a difficulty to 5 (D408), a stability to
/// zero, unset (D412). This seeds rows under the schema before it, finishes migrating, and reads them back. SQLite holds an
/// infinity but no <c>NaN</c> in a <c>NOT NULL</c> column, so the infinities are what it can be tested with; the Postgres twin
/// is <see cref="PgMemoryNonFiniteHealMigrationTests"/>.</summary>
public sealed class MemoryNonFiniteHealMigrationTests : IDisposable
{
    private const long BeforeHeal = 202611281851;
    private readonly TempDbPath _path = new("nonfinite-heal");

    public void Dispose() => _path.Dispose();

    [Fact]
    public async Task Non_finite_weights_difficulties_and_stabilities_are_healed_and_finite_rows_kept()
    {
        var connectionString = new SqliteConnectionStringBuilder { DataSource = _path.Path }.ToString();
        MemoryAgePrimitivesBackfillTests.SeedPragmas(connectionString);
        MemoryAgePrimitivesBackfillTests.RunTo(connectionString, BeforeHeal);

        long healed, kept;
        using (var conn = new SqliteConnection(connectionString))
        {
            conn.Open();
            const string node = """
                INSERT INTO lyntai_memory_node (engine, task_key, scope, headline, content, content_hash, grade, created_at,
                    last_recalled_position, recall_count, stability, difficulty)
                VALUES ('e', 't', 's', @content, @content, @content, 1, '2026-01-01T00:00:00Z', 3, 0, @stability, @difficulty)
                RETURNING id
                """;
            healed = conn.ExecuteScalar<long>(node, new { content = "healed", stability = double.PositiveInfinity, difficulty = double.NegativeInfinity });
            kept = conn.ExecuteScalar<long>(node, new { content = "kept", stability = 0.000123, difficulty = 7.25 });
            conn.Execute("""
                INSERT INTO lyntai_memory_edge (from_id, to_id, kind, weight, strengthened_position)
                VALUES (@healed, @kept, '', @infinite, 2), (@kept, @healed, '', @negative, 2), (@healed, @kept, 'cites', 2.5, 2)
                """, new { healed, kept, infinite = double.PositiveInfinity, negative = double.NegativeInfinity });
            const string review = """
                INSERT INTO lyntai_memory_review (engine, node_id, batch_id, created_at, pre_age, pre_stability, pre_difficulty,
                    pre_strength, pre_strength_age, grade, post_stability, post_difficulty)
                VALUES ('e', @node, '00000000-0000-0000-0000-000000000001', '2026-01-01T00:00:00Z', 1, @pre, @preDifficulty, 0, 0, 3, @post, @postDifficulty)
                """;
            conn.Execute(review, new { node = healed, pre = double.NegativeInfinity, preDifficulty = double.PositiveInfinity,
                post = double.PositiveInfinity, postDifficulty = double.NegativeInfinity });
            conn.Execute(review, new { node = kept, pre = 4.5, preDifficulty = 6.5, post = 9.75, postDifficulty = 3.5 });
        }

        MemoryAgePrimitivesBackfillTests.RunTo(connectionString, null);

        IMemoryGraphStore store = new SqliteMemoryGraphStore(new SqliteConnectionFactory(_path.Path));
        var healedNode = (await store.GetAsync("e", healed))!;
        var keptNode = (await store.GetAsync("e", kept))!;
        Assert.Equal((0d, 5d), (healedNode.Stability, healedNode.Difficulty));
        Assert.Equal((0.000123, 7.25), (keptNode.Stability, keptNode.Difficulty));

        using (var conn = new SqliteConnection(connectionString))
        {
            var weights = conn.Query<(long From, string Kind, double Weight)>(
                "SELECT from_id AS \"From\", kind AS Kind, CAST(weight AS REAL) AS Weight FROM lyntai_memory_edge").ToList();
            Assert.Equal(1, weights.Single(w => w.From == healed && w.Kind == "").Weight);
            Assert.Equal(1, weights.Single(w => w.From == kept).Weight);
            Assert.Equal(2.5, weights.Single(w => w.Kind == "cites").Weight);
        }

        var reviews = (await store.ReviewsAsync("e")).ToDictionary(r => r.NodeId);
        Assert.Equal((0d, 5d, 0d, 5d), (reviews[healed].PreStability, reviews[healed].PreDifficulty,
            reviews[healed].PostStability, reviews[healed].PostDifficulty));
        Assert.Equal((4.5, 6.5, 9.75, 3.5), (reviews[kept].PreStability, reviews[kept].PreDifficulty,
            reviews[kept].PostStability, reviews[kept].PostDifficulty));
    }
}
