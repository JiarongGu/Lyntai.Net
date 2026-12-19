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
        UPDATE lyntai_memory_node SET difficulty = 5 WHERE difficulty {NonFinite};
        UPDATE lyntai_memory_node SET stability = 0 WHERE stability {NonFinite};
        UPDATE lyntai_memory_review SET pre_difficulty = 5 WHERE pre_difficulty {NonFinite};
        UPDATE lyntai_memory_review SET post_difficulty = 5 WHERE post_difficulty {NonFinite};
        UPDATE lyntai_memory_review SET pre_stability = 0 WHERE pre_stability {NonFinite};
        UPDATE lyntai_memory_review SET post_stability = 0 WHERE post_stability {NonFinite};
        """);

    // nothing to undo: the value healed is not recoverable, and the stores read it as healed anyway
    public override void Down()
    {
    }
}
