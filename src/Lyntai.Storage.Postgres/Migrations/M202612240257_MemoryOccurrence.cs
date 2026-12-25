using FluentMigrator;

namespace Lyntai.Storage.Postgres.Migrations;

/// <summary>Which happening an entry is (<c>occurrence</c>, the caller's own key). NULLABLE, NULL for every earlier row, and not
/// indexed: identity stays on <c>content_hash</c>, whose value covers a stated occurrence (<c>MemoryContentKey</c>).</summary>
[Migration(202612240257)]
[Tags(nameof(StorageFeature.Memory), StorageFeatures.AllTag)]
public sealed class M202612240257_MemoryOccurrence : Migration
{
    public override void Up() => Execute.Sql("ALTER TABLE lyntai_memory_node ADD COLUMN occurrence TEXT NULL");

    public override void Down() => Execute.Sql("ALTER TABLE lyntai_memory_node DROP COLUMN occurrence");
}
