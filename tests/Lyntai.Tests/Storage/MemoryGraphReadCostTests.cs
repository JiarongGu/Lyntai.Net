using System.Data.Common;
using Lyntai.Memory;
using Lyntai.Storage;
using Lyntai.Storage.Sqlite;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Lyntai.Tests.Storage;

/// <summary>A read that starts from named entries costs what their edges cost, whatever else the task holds. SQLite has no
/// statistics here, so a join left to its planner can start from the task and probe every entry in it against the edges;
/// the rows are the same and only the work grows. The work is counted in SQLite's own instructions, not in time.</summary>
public sealed class MemoryGraphReadCostTests : IDisposable
{
    private const string Engine = "e", Task1 = "t", Scope = "s";
    private readonly TempDb _db = new();
    public void Dispose() => _db.Dispose();

    [Theory]
    [InlineData("neighbours")]
    [InlineData("typed links")]
    [InlineData("preceding in a scope")]
    public async Task A_read_from_named_entries_does_not_grow_with_the_task(string read)
    {
        var counting = new CountingFactory(_db.Factory);
        var store = new SqliteMemoryGraphStore(counting);
        var ids = new List<long>();
        for (var i = 0; i < 12; i++) ids.Add(await WriteAsync(store, $"linked {i}", Scope));
        await store.LinkManyAsync(Engine, [.. ids.Skip(1).Select((id, i) => new GraphEdgeWrite(id, ids[i], "k"))]);

        async Task<long> CostAsync()
        {
            counting.Steps = 0;
            switch (read)
            {
                case "neighbours":
                    Assert.NotEmpty(await store.NeighboursAsync(Engine, Task1, new GraphNeighbourRequest([ids[4], ids[8]], 10)));
                    break;
                case "typed links":
                    Assert.NotEmpty(await store.LinksAmongAsync(Engine, Task1, ids, ["k"]));
                    break;
                default:
                    Assert.Equal(ids[4], (await store.PrecedingAsync(Engine, Task1, new GraphPrecedingRequest(ids[5]) { Scope = Scope }))!.Id);
                    break;
            }
            return counting.Steps;
        }

        var small = await CostAsync();
        // linked to none of the twelve, so the reads above return the same rows
        for (var i = 0; i < 200; i++) await WriteAsync(store, $"unrelated {i}", "other");
        var large = await CostAsync();

        Assert.True(small > 0, "the instruction counter saw nothing, so this test measures nothing");
        Assert.True(large <= small * 1.5, $"{read}: {small} instructions among 12 entries, {large} among 212");
    }

    private static Task<long> WriteAsync(SqliteMemoryGraphStore store, string content, string scope) =>
        store.UpsertAsync(new GraphNodeWrite(Engine, Task1, scope, content, content, MemoryGrade.Associative, 1, 1, null));

    /// <summary>Counts the virtual-machine instructions every connection it opens runs.</summary>
    private sealed class CountingFactory(IDbConnectionFactory inner) : IDbConnectionFactory
    {
        public long Steps;

        public DbConnection Open() => Count(inner.Open());

        public async Task<DbConnection> OpenAsync(CancellationToken ct = default) => Count(await inner.OpenAsync(ct));

        private DbConnection Count(DbConnection connection)
        {
            raw.sqlite3_progress_handler(((SqliteConnection)connection).Handle!, 1, _ => { Steps++; return 0; }, null);
            return connection;
        }
    }
}
