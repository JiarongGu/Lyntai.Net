namespace Lyntai.Inference.Caching;

/// <summary>What the response cache keyed one call on, carried on the request to the client and router that serve it:
/// they route over the live route it already read, and mark a reply that came from anything the key does not
/// name.</summary>
/// <param name="consumer">Whose live route was read.</param>
/// <param name="route">The live route, empty when none is set; null when this cache reads none.</param>
/// <param name="candidates">The client's own candidates; null when it cannot say.</param>
internal sealed class KeyedRouting(
    string consumer, IReadOnlyList<ProviderCandidate>? route, IReadOnlyList<ProviderCandidate>? candidates)
{
    /// <summary>Whether the key names a live route.</summary>
    public bool NamesRoute => route is { Count: > 0 };

    /// <summary>True once the call was routed over something the key does not name; its reply must not be stored.</summary>
    public bool Departed { get; private set; }

    public void Depart() => Departed = true;

    /// <summary>The route already read for <paramref name="forConsumer"/>, or null when it must be read now: the cache
    /// read none, or a layer under it moved the call to another consumer.</summary>
    public IReadOnlyList<ProviderCandidate>? RouteFor(string forConsumer) => forConsumer == consumer ? route : null;

    /// <summary>Marks the call when the client routes over <paramref name="given"/> and the key was made from another
    /// list — an edit to the run-time registry landed in between.</summary>
    public void Check(IReadOnlyList<ProviderCandidate> given)
    {
        if (candidates is not null && !candidates.SequenceEqual(given)) Depart();
    }
}
