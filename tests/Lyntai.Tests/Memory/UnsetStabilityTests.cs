using Lyntai.Memory;
using Lyntai.Memory.Engines;
using Lyntai.Memory.Forgetting;
using Lyntai.Storage.InMemory;
using Lyntai.Storage.Sqlite;
using Lyntai.Tests.Storage;

namespace Lyntai.Tests.Memory;

/// <summary>An entry stored with a non-finite stability is UNSET, and every reader of the engine reads it as the policy's
/// initial stability: the recall's retrievability, the count's burial and the store's own prune alike (<c>docs/DECISIONS.md</c>
/// D412). The store-level half is <see cref="MemoryGraphStoreContract"/>'s, on every backend.</summary>
public class UnsetStabilityTests
{
    private const string Engine = "g";
    private const string Task = "t";

    private static readonly GraphMemoryOptions Still = new()
    {
        ReinforceOn = MemoryReinforcementActs.None,
        CoRecallCap = 0,
        LogReviews = false,
    };

    public static TheoryData<string> Backends => ["memory", "sqlite"];

    private static (IMemoryGraphStore Store, IDisposable? Db) Open(string backend)
    {
        if (backend == "memory") return (new InMemoryMemoryGraphStore(), null);
        var db = new TempDb();
        return (new SqliteMemoryGraphStore(db.Factory), db);
    }

    private static Task<long> Write(IMemoryGraphStore store, string content, double stability, double advance, string scope = "s") =>
        store.UpsertAsync(new GraphNodeWrite(Engine, Task, scope, content, content, MemoryGrade.Associative, stability, advance, null));

    // SQLite alone: the in-memory store held the NaN before D412, and the curve read a NaN as it reads an unset zero, so a recall there
    // could not tell the two apart; that store's half is the contract's fact on what it stores.
    [Fact]
    public async Task An_unset_entry_recalls_as_one_at_the_initial_stability()
    {
        var (store, db) = Open("sqlite");
        using var _ = db;
        var policy = new DsrRetrievability();
        await Write(store, "the reference fact about the harbour", policy.InitialStability, 1);
        await Write(store, "the unset fact about the harbour", double.NaN, 0);   // the same position as the reference
        await Write(store, "unrelated filler", policy.InitialStability, 15, scope: "filler");

        var engine = new GraphMemoryEngine(Engine, store, Still);
        var items = (await engine.RecallAsync(new MemoryQuery(Task, "s", "harbour"))).Items;

        var reference = Assert.Single(items, i => i.Headline.Contains("reference", StringComparison.Ordinal));
        var unset = Assert.Single(items, i => i.Headline.Contains("unset", StringComparison.Ordinal));
        Assert.InRange(reference.Retrievability, 0.01, 0.99);
        Assert.Equal(reference.Retrievability, unset.Retrievability, 9);
    }

    [Theory]
    [MemberData(nameof(Backends))]
    public async Task The_engine_prunes_an_unset_entry_where_the_curve_buries_it_and_not_before(string backend)
    {
        var (store, db) = Open(backend);
        using var _ = db;
        var policy = new DsrRetrievability();
        var engine = new GraphMemoryEngine(Engine, store, Still);
        var unset = await Write(store, "the unset fact", double.NaN, 1);

        // young: retrievable as an entry at the initial stability is, so neither counted buried nor pruned (the floor would prune it)
        await Write(store, "filler one", policy.InitialStability, policy.InitialStability / 4, scope: "filler");
        Assert.Equal(0, (await engine.CountAsync(Task, "s", minRetrievability: 0.5))!.Buried);
        Assert.Equal(0, await engine.PruneAsync(Task, "s", minRetrievability: 0.5));
        Assert.NotNull(await store.GetAsync(Engine, unset));

        // old past the policy's own cutoff at the initial stability: buried, and the store's prune removes it
        await Write(store, "filler two", policy.InitialStability, policy.InitialStability * policy.CandidateCutoff(0.5) * 2, scope: "filler");
        Assert.Equal(1, (await engine.CountAsync(Task, "s", minRetrievability: 0.5))!.Buried);
        Assert.Equal(1, await engine.PruneAsync(Task, "s", minRetrievability: 0.5));
        Assert.Null(await store.GetAsync(Engine, unset));
    }
}
