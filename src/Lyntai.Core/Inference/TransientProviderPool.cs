namespace Lyntai.Inference;

/// <summary>The NEVER-REUSE strategy: every call builds a fresh instance, and the pool holds none of them.
///
/// <para>For the host that wants configuration re-read and applied on every single call. Registering this
/// instead of <see cref="BoundedProviderPool{TProvider}"/> changes that behaviour without touching a
/// single call site. Each instance's key is still recorded, so dead-host cooldown and admission control stay
/// keyed on the CONFIGURATION, which is what rebuilding a provider by hand fails to do.</para>
///
/// <para><b>Nothing is retained, the last instance included.</b> An instance can be reclaimed as soon as its callers
/// drop it, no clock is read, and no lock is held while a factory runs, so a slow one delays only its own call. A
/// <see cref="BoundedProviderPool{TProvider}"/> with <see cref="ProviderPoolOptions.IdleTimeout"/> at zero also
/// builds on every call, but keeps the last instance and builds one at a time.</para>
///
/// <para><b>Not for a provider that owns anything expensive or exclusive.</b> This pool never disposes what it
/// hands out, for the reason <see cref="IProviderPool{TProvider}.Retire"/> gives, so an <see cref="IDisposable"/>
/// provider is constructed on every call and released by nobody. Anything a provider serializes with its OWN
/// field stops serializing, because each call gets a new field; and anything it loads LAZILY is loaded again per
/// call, which for a local GGUF backend is gigabytes of native weights. Use
/// <see cref="BoundedProviderPool{TProvider}"/> for those, or implement a lease-based pool.</para></summary>
/// <typeparam name="TProvider">The provider seam being pooled.</typeparam>
public sealed class TransientProviderPool<TProvider> : IProviderPool<TProvider>
    where TProvider : class, IProviderIdentity
{
    private readonly BuiltProviders<TProvider> _built = new();
    private long _created;

    /// <inheritdoc/>
    public TProvider GetOrAdd(ProviderKey key, Func<TProvider> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        var instance = _built.Build(key, factory);
        Interlocked.Increment(ref _created);
        return instance;
    }

    /// <inheritdoc/>
    public bool TryGetKey(TProvider instance, out ProviderKey key) => _built.TryGetKey(instance, out key);

    /// <inheritdoc/>
    /// <remarks>Always false — nothing is retained, so there is never an entry to retire.</remarks>
    public bool Retire(ProviderKey key) => false;

    /// <inheritdoc/>
    /// <remarks>Always 0 — see <see cref="Retire"/>. The blank-slot guard still runs: swapping which strategy
    /// is registered must change REUSE and nothing else, so a call that is a bug under
    /// <see cref="BoundedProviderPool{TProvider}"/> cannot quietly succeed here.</remarks>
    public int RetireSlot(string slot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slot);
        return 0;
    }

    /// <inheritdoc/>
    public ProviderPoolStatistics Statistics =>
        new(Live: 0, Created: Interlocked.Read(ref _created), Reused: 0, Retired: 0);
}
