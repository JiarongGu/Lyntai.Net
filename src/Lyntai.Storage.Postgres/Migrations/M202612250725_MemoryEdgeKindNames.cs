using FluentMigrator;

namespace Lyntai.Storage.Postgres.Migrations;

/// <summary>Gives the links an engine drew before its kinds were named (<c>docs/DECISIONS.md</c> D387) the names it gives them now:
/// <c>similar</c> becomes <c>resembles</c>, <c>subject</c> becomes <c>shares-subject</c>. Without it a re-link or a repeated write draws
/// a second link beside the old one, and both count. Where a pair holds both, the one under today's name stands. A link with no kind
/// keeps none: nothing says whether a recall drew it or the application.</summary>
[Migration(202612250725)]
[Tags(nameof(StorageFeature.Memory), StorageFeatures.AllTag)]
public sealed class M202612250725_MemoryEdgeKindNames : Migration
{
    // literals, not MemoryEdgeKinds: a migration's effect is history, and must not move if a name ever does
    public override void Up() => Execute.Sql("""
        DELETE FROM lyntai_memory_edge old USING lyntai_memory_edge named
        WHERE old.from_id = named.from_id AND old.to_id = named.to_id
            AND ((old.kind = 'similar' AND named.kind = 'resembles') OR (old.kind = 'subject' AND named.kind = 'shares-subject'));
        UPDATE lyntai_memory_edge SET kind = CASE kind WHEN 'similar' THEN 'resembles' ELSE 'shares-subject' END
        WHERE kind IN ('similar', 'subject');
        """);

    // nothing to undo: which link had the older name is not recorded, and every reader takes the newer one
    public override void Down()
    {
    }
}
