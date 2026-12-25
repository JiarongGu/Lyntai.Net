using FluentMigrator;

namespace Lyntai.Storage.Postgres.Migrations;

/// <summary>The indexes a memory read or delete that starts from one entry, scope or task needs to stop there (<c>docs/DECISIONS.md</c>
/// D416). A node's scope index gains the id and a task index joins it, so the entry written before another is one seek; the subject
/// lookup leads with the task, so a task's own subjects no longer cost every task's; and <c>node_id</c> is indexed, because
/// the cascade from a deleted node scanned the whole subject table (D296).
/// <para>A metadata pair carries its entry's engine and task, and its index leads with them, so the entry before another by a
/// value is one seek too: led by the key and value alone, it read every other task's entries of that value first.</para>
/// <para>The task index leads with <c>engine || ''</c>, so that only the statement written for it can use it: led by the plain
/// column it also serves a read of one scope, and before statistics exist the planner took it and read the whole task.</para>
/// <para><b>Postgres-only.</b> A SQLite index already ends in the row's id, and its <c>node_id</c> index is
/// <c>M202611091017_MemorySubjectNodeIndex</c>.</para></summary>
[Migration(202612240226)]
[Tags(nameof(StorageFeature.Memory), StorageFeatures.AllTag)]
public sealed class M202612240226_MemoryReadIndexes : Migration
{
    public override void Up()
    {
        Execute.Sql("CREATE INDEX ix_lyntai_memory_node_scope_id ON lyntai_memory_node(engine, task_key, scope, id)");
        Execute.Sql("DROP INDEX IF EXISTS ix_lyntai_memory_node_scope"); // the one above begins with its columns
        Execute.Sql("CREATE INDEX ix_lyntai_memory_node_task_id ON lyntai_memory_node((engine || ''), task_key, id)");
        Execute.Sql("""
            CREATE INDEX ix_lyntai_memory_subject_task
            ON lyntai_memory_subject(engine, task_key, subject, scope, node_id DESC)
            """);
        Execute.Sql("DROP INDEX IF EXISTS ix_lyntai_memory_subject_lookup"); // every lookup names the task, so the order above serves it too
        Execute.Sql("CREATE INDEX ix_lyntai_memory_subject_node ON lyntai_memory_subject(node_id)");
        Execute.Sql("DROP INDEX IF EXISTS ix_lyntai_memory_node_meta_kp"); // before the backfill, which would maintain it
        Execute.Sql("ALTER TABLE lyntai_memory_node_meta ADD COLUMN engine TEXT NULL, ADD COLUMN task_key TEXT NULL");
        Execute.Sql("""
            UPDATE lyntai_memory_node_meta m SET engine = n.engine, task_key = n.task_key
            FROM lyntai_memory_node n WHERE n.id = m.node_id
            """);
        Execute.Sql("ALTER TABLE lyntai_memory_node_meta ALTER COLUMN engine SET NOT NULL, ALTER COLUMN task_key SET NOT NULL");
        Execute.Sql(MetaSync("node_id, key, value, engine, task_key", "NEW.id, j.key, j.value, NEW.engine, NEW.task_key"));
        Execute.Sql("""
            CREATE INDEX ix_lyntai_memory_node_meta_task
            ON lyntai_memory_node_meta(engine, task_key, key, left(value, 256), node_id)
            """);
    }

    // the function M202611281851_MemoryNodeMeta made, with the columns each version of the table has
    private static string MetaSync(string columns, string values) => $"""
        CREATE OR REPLACE FUNCTION lyntai_memory_node_meta_sync() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            IF TG_OP = 'UPDATE' THEN
                DELETE FROM lyntai_memory_node_meta WHERE node_id = OLD.id;
            END IF;
            IF NEW.metadata IS NOT NULL THEN
                BEGIN
                    INSERT INTO lyntai_memory_node_meta ({columns})
                    SELECT {values} FROM jsonb_each_text(NEW.metadata::jsonb) j WHERE j.value IS NOT NULL;
                EXCEPTION WHEN invalid_text_representation OR invalid_parameter_value OR untranslatable_character THEN NULL;
                END;
            END IF;
            RETURN NULL;
        END
        $$
        """;

    public override void Down()
    {
        Execute.Sql("DROP INDEX IF EXISTS ix_lyntai_memory_node_meta_task");
        Execute.Sql(MetaSync("node_id, key, value", "NEW.id, j.key, j.value"));
        Execute.Sql("ALTER TABLE lyntai_memory_node_meta DROP COLUMN engine, DROP COLUMN task_key");
        Execute.Sql("CREATE INDEX ix_lyntai_memory_node_meta_kp ON lyntai_memory_node_meta(key, left(value, 256), node_id)");
        Execute.Sql("DROP INDEX IF EXISTS ix_lyntai_memory_subject_node");
        Execute.Sql("""
            CREATE INDEX ix_lyntai_memory_subject_lookup
            ON lyntai_memory_subject(engine, subject, task_key, scope, node_id DESC)
            """);
        Execute.Sql("DROP INDEX IF EXISTS ix_lyntai_memory_subject_task");
        Execute.Sql("DROP INDEX IF EXISTS ix_lyntai_memory_node_task_id");
        Execute.Sql("CREATE INDEX ix_lyntai_memory_node_scope ON lyntai_memory_node(engine, task_key, scope)");
        Execute.Sql("DROP INDEX IF EXISTS ix_lyntai_memory_node_scope_id");
    }
}
