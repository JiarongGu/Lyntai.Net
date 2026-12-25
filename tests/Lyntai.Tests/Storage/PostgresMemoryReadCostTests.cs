using System.Data.Common;
using System.Text.Json;
using Dapper;
using Lyntai.Memory;
using Lyntai.Storage;
using Lyntai.Storage.Postgres;
using Npgsql;
using Xunit;

namespace Lyntai.Tests.Storage;

/// <summary>The Postgres twin of <see cref="MemoryGraphReadCostTests"/>: what starts from named entries costs what those entries
/// hold, whatever else the table holds. A planner with no statistics yet, or with statistics taken before a task was
/// written, starts from the task, and one with good statistics can walk every newer entry of every task, so each case is measured
/// before and after an <c>ANALYZE</c>. The work is the pages the costliest statement touched, read from the plans the server
/// reports for the store's own statements.</summary>
[Collection("postgres")]
public sealed class PostgresMemoryReadCostTests(PostgresFixture pg)
{
    private const int Unrelated = 5000;

    [SkippableTheory]
    [InlineData("get")]
    [InlineData("reinforce")]
    [InlineData("seed a scope")]
    [InlineData("neighbours")]
    [InlineData("typed links")]
    [InlineData("preceding in a scope", "s")]
    [InlineData("preceding in a task", "s")]
    [InlineData("preceding in a thread")]
    [InlineData("preceding in a reopened thread")]
    [InlineData("preceding in a thread new to the task")]
    [InlineData("nodes by subject")]
    [InlineData("known subjects", null)] // a task's own subjects are what this one reads
    [InlineData("delete")]
    [InlineData("conditional delete")]
    public async Task What_starts_from_named_entries_does_not_grow_with_the_rest_of_the_table(string call, string? growingScope = "elsewhere")
    {
        pg.Require();
        var engine = $"cost-{Guid.NewGuid():N}";
        var plans = new ExplainingFactory(pg.ConnectionString);
        var store = new PostgresMemoryGraphStore(pg.Factory);
        var explained = new PostgresMemoryGraphStore(plans);
        var ids = new List<long>();
        for (var i = 0; i < 12; i++)
        {
            ids.Add(await store.UpsertAsync(new GraphNodeWrite(engine, "t", "s", $"linked {i}", $"linked {i}", MemoryGrade.Associative, 1, 1,
                i == 0 ? new Dictionary<string, string> { ["thread"] = "ours", ["topic"] = "old" } : new() { ["thread"] = "ours" })));
            await store.RecordSubjectsAsync(engine, ids[i], ["ours"]);
        }
        await store.LinkManyAsync(engine, [.. ids.Skip(1).Select((id, i) => new GraphEdgeWrite(id, ids[i], "k"))]);

        var spent = 0; // each delete takes an entry of its own
        async Task<(long Pages, string Result)> CostAsync()
        {
            var doomed = call.EndsWith("delete", StringComparison.Ordinal) ? ids[spent++] : 0;
            var judged = call == "conditional delete" ? await store.GetAsync(engine, doomed) : null;
            plans.Pages.Clear();
            var result = call switch
            {
                "get" => $"{(await explained.GetAsync(engine, ids[6]))?.Id}",
                "reinforce" => $"{await explained.TouchAsync(engine, [new GraphTouch(ids[6], 1)]).ContinueWith(t => t.IsCompletedSuccessfully)}",
                "seed a scope" => string.Join(",", (await explained.SeedAsync(engine, "t", "s", null, 20)).Select(n => n.Id)),
                "neighbours" => string.Join(",", (await explained.NeighboursAsync(engine, "t", new GraphNeighbourRequest([ids[6], ids[9]], 10))).Select(n => n.Node.Id)),
                "typed links" => string.Join(",", (await explained.LinksAmongAsync(engine, "t", ids, ["k"])).Select(l => l.From)),
                // from above every entry, where a new write stands
                "preceding in a scope" => $"{(await explained.PrecedingAsync(engine, "t", new(long.MaxValue) { Scope = "s" }))?.Id}",
                "preceding in a task" => $"{(await explained.PrecedingAsync(engine, "t", new(long.MaxValue)))?.Id}",
                "preceding in a thread" => $"{(await explained.PrecedingAsync(engine, "t",
                    new(long.MaxValue) { MetadataKey = "thread", MetadataValue = "ours" }))?.Id}",
                // another task's entries carry the same value: this task's own is its oldest, or there is none
                "preceding in a reopened thread" => $"{(await explained.PrecedingAsync(engine, "t",
                    new(long.MaxValue) { MetadataKey = "topic", MetadataValue = "old" }))?.Id}",
                "preceding in a thread new to the task" => $"none{(await explained.PrecedingAsync(engine, "t",
                    new(long.MaxValue) { MetadataKey = "topic", MetadataValue = "new" }))?.Id}",
                "nodes by subject" => string.Join(",", await explained.NodesBySubjectAsync(engine, "t", null, "ours", 5)),
                "known subjects" => string.Join(",", await explained.KnownSubjectsAsync(engine, "t", null, 10)),
                "delete" => $"{await explained.DeleteAsync(engine, [doomed])}",
                _ => $"{(await explained.DeleteIfUnchangedAsync(engine, [judged!])).Count}",
            };
            Assert.False(result is "" or "0", $"{call} found nothing, so this would measure nothing");
            Assert.NotEmpty(plans.Pages); // no plan came back, so this would measure nothing
            return (plans.Pages.Max(), result);
        }

        try
        {
            var small = await CostAsync();
            await using var conn = new NpgsqlConnection(pg.ConnectionString);
            // the task's own are OLDER than the twelve, as in a task gone quiet, and another task's are newer
            var topic = call == "preceding in a thread new to the task" ? "new" : "old";
            foreach (var (task, scope, sign) in new[] { ("t", growingScope, -1), ("other", "elsewhere", 1) }.Where(b => b.Item2 is not null))
                await conn.ExecuteAsync("""
                    WITH written AS (
                        INSERT INTO lyntai_memory_node (id, engine, task_key, scope, headline, content, content_hash, grade, metadata, created_at,
                            last_recalled_position, stability)
                        SELECT @sign * nextval('lyntai_memory_node_id_seq'), @engine, @task, @scope, 'h', 'unrelated ' || k, 'h' || k, 1,
                            CASE WHEN @task = 't' THEN '{"thread":"theirs"}' ELSE '{"thread":"theirs","topic":"' || @topic || '"}' END, now(), 1, 1
                        FROM generate_series(1, @count) k RETURNING id)
                    INSERT INTO lyntai_memory_subject (engine, node_id, task_key, scope, subject)
                    SELECT @engine, id, @task, @scope, 'theirs' || (g * 50 + abs(id) % 50) FROM written, generate_series(1, 3) g
                    """, new { engine, task, scope, sign, topic, count = Unrelated });
            // and the task is still written to, so its own newest entry says nothing about where the thread is
            if (call is "preceding in a reopened thread" or "preceding in a thread new to the task")
                await store.UpsertAsync(new GraphNodeWrite(engine, "t", "s", "since", "since", MemoryGrade.Associative, 1, 1, null));
            var unanalyzed = await CostAsync();
            await conn.ExecuteAsync("ANALYZE lyntai_memory_node; ANALYZE lyntai_memory_node_meta; ANALYZE lyntai_memory_subject; ANALYZE lyntai_memory_edge");
            var analyzed = await CostAsync();

            Assert.Equal((small.Result, small.Result), (unanalyzed.Result, analyzed.Result));
            // a taller index costs each seek a page or two; a walk of the unrelated entries costs hundreds
            var allowed = small.Pages * 3 + 20;
            Assert.True(unanalyzed.Pages <= allowed && analyzed.Pages <= allowed,
                $"{call}: {small.Pages} pages among 12 entries; among {Unrelated} more, {unanalyzed.Pages} before ANALYZE and {analyzed.Pages} after");
        }
        finally
        {
            await using var conn = new NpgsqlConnection(pg.ConnectionString);
            await conn.ExecuteAsync("DELETE FROM lyntai_memory_node WHERE engine = @engine", new { engine });
            // or the next case's first measurement reads the pages this one leaves behind, and nothing after it looks like growth
            await conn.ExecuteAsync("VACUUM lyntai_memory_node, lyntai_memory_node_meta, lyntai_memory_subject, lyntai_memory_edge");
        }
    }

    /// <summary>Opens connections whose server reports the executed plan of every statement, those a trigger runs included, and keeps
    /// the pages each one touched. Its own unpooled connections: the settings are the session's.</summary>
    private sealed class ExplainingFactory(string connectionString) : IDbConnectionFactory
    {
        private readonly string _connectionString =
            new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false, CommandTimeout = 20 }.ConnectionString;

        public List<long> Pages { get; } = [];

        public DbConnection Open() => throw new NotSupportedException("the graph store opens asynchronously");

        public async Task<DbConnection> OpenAsync(CancellationToken ct = default)
        {
            var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync(ct);
            await conn.ExecuteAsync("""
                LOAD 'auto_explain'; SET auto_explain.log_min_duration = 0; SET auto_explain.log_analyze = on;
                SET auto_explain.log_buffers = on; SET auto_explain.log_timing = off; SET auto_explain.log_nested_statements = on;
                SET auto_explain.log_format = json; SET client_min_messages = log
                """);
            conn.Notice += (_, e) =>
            {
                var at = e.Notice.MessageText.IndexOf("plan:", StringComparison.Ordinal);
                if (at < 0) return;
                using var doc = JsonDocument.Parse(e.Notice.MessageText[(at + "plan:".Length)..]);
                var plan = doc.RootElement.GetProperty("Plan");
                Pages.Add(plan.GetProperty("Shared Hit Blocks").GetInt64() + plan.GetProperty("Shared Read Blocks").GetInt64());
            };
            return conn;
        }
    }
}
