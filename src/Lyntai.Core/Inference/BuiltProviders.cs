using System.Runtime.CompilerServices;

namespace Lyntai.Inference;

/// <summary>What every shipped pooling strategy does the same: check an instance as it is built, and remember the
/// configuration it was built for. Holding the instance, locking and counting are each strategy's own. Thread-safe,
/// and takes no lock around the factory.</summary>
internal sealed class BuiltProviders<TProvider> where TProvider : class, IProviderIdentity
{
    // weak keys: this record must never be the reason an instance stays alive
    private readonly ConditionalWeakTable<TProvider, StrongBox<ProviderKey>> _keys = [];

    internal TProvider Build(ProviderKey key, Func<TProvider> factory)
    {
        var instance = factory() ?? throw new InvalidOperationException(
            $"the factory for '{key}' returned null");
        ProviderPoolGuard.EnsureBuiltIdMatchesSlot(instance, key);

        _keys.AddOrUpdate(instance, new StrongBox<ProviderKey>(key));
        return instance;
    }

    internal bool TryGetKey(TProvider instance, out ProviderKey key)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (_keys.TryGetValue(instance, out var box)) { key = box.Value; return true; }
        key = default;
        return false;
    }
}
