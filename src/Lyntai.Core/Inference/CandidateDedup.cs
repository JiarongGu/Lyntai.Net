
namespace Lyntai.Inference;

/// <summary>Drops repeat (ProviderId, Model) candidates — first wins, order preserved — so a
/// misconfigured list that re-prepends the primary never retries it. Internal: a router
/// implementation detail, not consumer surface (tests reach it via InternalsVisibleTo).
///
/// <para><b>The provider-id half compares case-INSENSITIVELY</b>, matching how every other id in the tree is
/// matched (<c>ProviderPoolGuard</c>, <c>IToolRegistry</c>,
/// <c>IJobHandlerRegistry</c>, <c>BoundedProviderPool</c>) and how <see cref="Lyntai.Inference.TextRouter"/> resolves one.
/// Otherwise <c>[openai, OpenAI]</c> would survive dedup as two candidates that both select the one provider
/// — re-attempting a backend that just failed, and inflating the count that
/// <see cref="RoutingPolicy.ExemptSoleCandidate"/> reads. The MODEL half stays ORDINAL: a model id is a
/// vendor's opaque string this library does not own, and two casings of one are not reliably the same
/// endpoint.</para></summary>
internal static class CandidateDedup
{
    public static IReadOnlyList<ProviderCandidate> Dedup(IEnumerable<ProviderCandidate> candidates)
    {
        var seen = new HashSet<(string ProviderId, string? Model)>(PairComparer.Instance);
        var result = new List<ProviderCandidate>();
        foreach (var candidate in candidates)
        {
            if (seen.Add((candidate.ProviderId, candidate.Model))) result.Add(candidate);
        }
        return result;
    }

    /// <summary>Case-insensitive on the id, ordinal on the model — see the type doc for why the two halves
    /// differ. Nulls are tolerated rather than thrown on: a hand-built candidate list is consumer input, and
    /// the tuple's default comparer used to accept them.</summary>
    private sealed class PairComparer : IEqualityComparer<(string ProviderId, string? Model)>
    {
        public static readonly PairComparer Instance = new();

        public bool Equals((string ProviderId, string? Model) x, (string ProviderId, string? Model) y) =>
            string.Equals(x.ProviderId, y.ProviderId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.Model, y.Model, StringComparison.Ordinal);

        public int GetHashCode((string ProviderId, string? Model) pair) => HashCode.Combine(
            pair.ProviderId is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(pair.ProviderId),
            pair.Model is null ? 0 : StringComparer.Ordinal.GetHashCode(pair.Model));
    }
}
