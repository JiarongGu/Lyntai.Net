using FluentMigrator;

namespace Lyntai.Storage.Sqlite.Migrations;

/// <summary>Which happening an entry is (<c>occurrence</c>, the caller's own key), so the same words can be more than one entry.
/// NULLABLE, and NULL is right for every earlier row: it is the ordinary entry in its words. Identity stays on <c>content_hash</c>,
/// whose value covers a stated occurrence (<c>MemoryContentKey</c>), so the unique index is unchanged; this column is what a read
/// and an export report.</summary>
[Migration(202612240257)]
[Tags(nameof(StorageFeature.Memory), StorageFeatures.AllTag)]
public sealed class M202612240257_MemoryOccurrence : Migration
{
    public override void Up() => Execute.Sql("ALTER TABLE lyntai_memory_node ADD COLUMN occurrence TEXT NULL");

    public override void Down() => Execute.Sql("ALTER TABLE lyntai_memory_node DROP COLUMN occurrence");
}
