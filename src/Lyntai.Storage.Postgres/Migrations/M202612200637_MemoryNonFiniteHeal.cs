using FluentMigrator;

namespace Lyntai.Storage.Postgres.Migrations;

/// <summary>Heals, once, the non-finite numbers a graph store wrote before it read them as none (<c>docs/DECISIONS.md</c> D413):
/// an edge weight becomes 1 and a difficulty 5 (D408), a stability zero, unset (D412), on nodes and review rows alike. Every
/// finite value is left as it was. Postgres holds <c>NaN</c> and both infinities, and compares a <c>NaN</c> equal to itself, so
/// <c>IN</c> finds all three.</summary>
[Migration(202612200637)]
[Tags(nameof(StorageFeature.Memory), StorageFeatures.AllTag)]
public sealed class M202612200637_MemoryNonFiniteHeal : Migration
{
    private const string NonFinite = "IN ('NaN'::float8, 'Infinity'::float8, '-Infinity'::float8)";

    // literals, not the records' defaults: a migration's effect is history, and must not move if a default ever does
    public override void Up() => Execute.Sql($"""
        UPDATE lyntai_memory_edge SET weight = 1 WHERE weight {NonFinite};
        UPDATE lyntai_memory_node SET
            difficulty = CASE WHEN difficulty {NonFinite} THEN 5 ELSE difficulty END,
            stability = CASE WHEN stability {NonFinite} THEN 0 ELSE stability END
        WHERE difficulty {NonFinite} OR stability {NonFinite};
        UPDATE lyntai_memory_review SET
            pre_difficulty = CASE WHEN pre_difficulty {NonFinite} THEN 5 ELSE pre_difficulty END,
            post_difficulty = CASE WHEN post_difficulty {NonFinite} THEN 5 ELSE post_difficulty END,
            pre_stability = CASE WHEN pre_stability {NonFinite} THEN 0 ELSE pre_stability END,
            post_stability = CASE WHEN post_stability {NonFinite} THEN 0 ELSE post_stability END
        WHERE pre_difficulty {NonFinite} OR post_difficulty {NonFinite} OR pre_stability {NonFinite} OR post_stability {NonFinite};
        """);

    // nothing to undo: the value healed is not recoverable, and the stores read it as healed anyway
    public override void Down()
    {
    }
}
