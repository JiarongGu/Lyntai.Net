using Lyntai.Inference;
using Lyntai.Inference.Caching;

namespace Lyntai.Tests.Fakes;

/// <summary>The production in-memory cache with a hook run ONCE, on the next miss — which falls after the front door
/// has keyed a call and before the router serves it, so a test can edit the routing exactly there.</summary>
public sealed class MissHookCache : IResponseCache
{
    private readonly InMemoryResponseCache _inner = new(new LyntaiOptions());

    public Func<Task>? OnNextMiss { get; set; }

    public async Task<TextResponse?> GetAsync(string key, CancellationToken ct = default)
    {
        if (await _inner.GetAsync(key, ct) is { } hit) return hit;
        var hook = OnNextMiss;
        OnNextMiss = null;
        if (hook is not null) await hook();
        return null;
    }

    public Task SetAsync(string key, TextResponse reply, TimeSpan? ttl = null, CancellationToken ct = default) =>
        _inner.SetAsync(key, reply, ttl, ct);

    public Task RemoveAsync(string key, CancellationToken ct = default) => _inner.RemoveAsync(key, ct);
}
