using System.Globalization;
using Lyntai.Memory;
using Lyntai.Memory.Linking;

namespace Lyntai.Benchmarks;

/// <summary>A limit on how similarity links an entry close to many others (a hub), which a walk would otherwise be drawn into
/// from everywhere. An experiment kept where it is measured, not a library option (<c>docs/DECISIONS.md</c> D421): over
/// LoCoMo both forms lose answers on an ordinary recall. A host that wants one writes a policy like
/// <see cref="HubLimitedLinking"/>.</summary>
/// <param name="MutualK">Link a pair only when each is among the other's this many nearest.</param>
/// <param name="MaxIncomingEdges">Stop linking an entry that already has this many resemblance edges.</param>
internal sealed record HubLimit(int? MutualK, int? MaxIncomingEdges)
{
    internal static HubLimit MutualNearest(int k) => new(AtLeastOne(k), null);

    internal static HubLimit MaxIncoming(int edges) => new(null, AtLeastOne(edges));

    private static int AtLeastOne(int value)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
        return value;
    }
}

/// <summary>The library's own similarity policy with <paramref name="limit"/> over the links it asks for, built on the public
/// seam alone. <see cref="SimilarityLinkingOptions.MaxLinks"/> would cut before the limit does, so it is left unset.</summary>
internal sealed class HubLimitedLinking(HubLimit limit, double minSimilarity = 0.6) : IMemoryLinkingPolicy
{
    private readonly SimilarityLinkingPolicy _similar = new(new SimilarityLinkingOptions { MinSimilarity = minSimilarity });

    public IReadOnlyCollection<string> EdgeKinds => _similar.EdgeKinds;

    public async ValueTask<IReadOnlyList<MemoryLink>> LinksAsync(MemoryLinkingContext context, CancellationToken ct)
    {
        var kept = new List<MemoryLink>();
        var rank = 0;
        foreach (var link in await _similar.LinksAsync(context, ct))
            if (await AdmitsAsync(context, link.To, rank++, ct)) kept.Add(link);
        return kept;
    }

    private async Task<bool> AdmitsAsync(MemoryLinkingContext context, long other, int rank, CancellationToken ct)
    {
        if (limit.MaxIncomingEdges is { } cap)
            return (await context.Reader.NeighboursAsync(
                new GraphNeighbourRequest([other], cap) { IncludedKinds = [MemoryEdgeKinds.Resembles] }, ct)).Count < cap;
        var k = limit.MutualK!.Value;
        if (rank >= k) return false;
        var theirs = await context.Reader.NearestAsync(other, k, ct)
            ?? throw new NotSupportedException("a mutual limit reads each candidate's stored vector, and this vector store cannot read one back.");
        var self = context.Id.ToString(CultureInfo.InvariantCulture);
        return theirs.Take(k).Any(m => string.Equals(m.Id, self, StringComparison.Ordinal));
    }
}
