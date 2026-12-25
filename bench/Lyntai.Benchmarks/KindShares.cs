using Lyntai.Memory;

namespace Lyntai.Benchmarks;

/// <summary>One walk's reads with a cap on how much of its bound each edge kind may fill, by the kind an item was reached
/// along; a kind not listed is unbounded and a direct hit is never capped. An experiment kept where it is measured, not a
/// library option (<c>docs/DECISIONS.md</c> D421): over LoCoMo it lost the evidence on 21 questions and gained it on none.
/// It holds one walk's counts, so each walk takes a new one.</summary>
/// <param name="engine">The engine the walk reads.</param>
/// <param name="shares">Each kind's share of the bound, from 0 to 1.</param>
/// <param name="maxItems">The walk's <see cref="MemoryWalkOptions.MaxItems"/>.</param>
internal sealed class KindShares(IMemoryEngine engine, IReadOnlyDictionary<string, double> shares, int maxItems)
    : IMemoryEngine, IExpandableMemory
{
    private readonly Dictionary<string, int> _left =
        shares.ToDictionary(s => s.Key, s => (int)Math.Floor(s.Value * maxItems), StringComparer.Ordinal);
    private readonly HashSet<MemoryRef> _held = [];

    public string Name => engine.Name;

    public MemoryGrades Supported => engine.Supported;

    public Task<MemoryWriteResult> RememberAsync(MemoryWrite write, CancellationToken ct = default) => engine.RememberAsync(write, ct);

    public async Task<MemoryRecall> RecallAsync(MemoryQuery query, CancellationToken ct = default) =>
        Within(await engine.RecallAsync(query, ct));

    public async Task<MemoryRecall> ExpandAsync(MemoryExpansion expansion, CancellationToken ct = default) =>
        Within(await ((IExpandableMemory)engine).ExpandAsync(expansion, ct));

    private MemoryRecall Within(MemoryRecall read) => read with { Items = [.. read.Items.Where(Holds)] };

    private bool Holds(MemoryItem item)
    {
        if (_held.Contains(item.Reference)) return true;   // held already, so this is its headline becoming whole
        if (item.Reach?.Kind is { } kind && _left.TryGetValue(kind, out var left))
        {
            if (left == 0) return false;
            _left[kind] = left - 1;
        }
        return _held.Add(item.Reference);
    }
}
