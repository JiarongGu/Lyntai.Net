using FluentMigrator;

namespace Lyntai.Storage.Sqlite.Migrations;

/// <summary>Heals, once, the non-finite numbers a graph store wrote before it read them as none (<c>docs/DECISIONS.md</c> D413):
/// an edge weight becomes 1 and a difficulty 5 (D408), a stability zero, unset (D412), on nodes and review rows alike. Every
/// finite value is left as it was. SQLite holds an infinity in a <c>REAL</c> column but never a <c>NaN</c>, which binds as NULL
/// and the <c>NOT NULL</c> columns refused; <c>9e999</c> is its spelling of infinity.</summary>
[Migration(202612200637)]
[Tags(nameof(StorageFeature.Memory), StorageFeatures.AllTag)]
public sealed class M202612200637_MemoryNonFiniteHeal : Migration
{
    // literals, not the records' defaults: a migration's effect is history, and must not move if a default ever does
    public override void Up() => Execute.Sql("""
        UPDATE lyntai_memory_edge SET weight = 1 WHERE weight IN (9e999, -9e999);
        UPDATE lyntai_memory_node SET
            difficulty = CASE WHEN difficulty IN (9e999, -9e999) THEN 5 ELSE difficulty END,
            stability = CASE WHEN stability IN (9e999, -9e999) THEN 0 ELSE stability END
        WHERE difficulty IN (9e999, -9e999) OR stability IN (9e999, -9e999);
        UPDATE lyntai_memory_review SET
            pre_difficulty = CASE WHEN pre_difficulty IN (9e999, -9e999) THEN 5 ELSE pre_difficulty END,
            post_difficulty = CASE WHEN post_difficulty IN (9e999, -9e999) THEN 5 ELSE post_difficulty END,
            pre_stability = CASE WHEN pre_stability IN (9e999, -9e999) THEN 0 ELSE pre_stability END,
            post_stability = CASE WHEN post_stability IN (9e999, -9e999) THEN 0 ELSE post_stability END
        WHERE pre_difficulty IN (9e999, -9e999) OR post_difficulty IN (9e999, -9e999)
            OR pre_stability IN (9e999, -9e999) OR post_stability IN (9e999, -9e999);
        """);

    // nothing to undo: the value healed is not recoverable, and the stores read it as healed anyway
    public override void Down()
    {
    }
}
