using System.Runtime.CompilerServices;
using Lyntai.Inference;
using Lyntai.Tests.Fakes;
using static Lyntai.Tests.Fakes.TestTimeouts;

namespace Lyntai.Tests.Inference;

public class TransientProviderPoolTests
{
    private static ProviderKey Key(string slot = "fake", string value = "a") =>
        ProviderKey.For(slot).With("v", value).Build();

    [Fact]
    public void Every_call_builds_a_new_instance()
    {
        var pool = new TransientProviderPool<FakeTextProvider>();
        var key = Key();

        var first = pool.GetOrAdd(key, () => new FakeTextProvider("fake"));
        var second = pool.GetOrAdd(key, () => new FakeTextProvider("fake"));

        Assert.NotSame(first, second);
    }

    // Without this, cooldown and admission fall back to the provider id under Transient and the whole
    // configuration-scoped story collapses for the strategy that needs it most.
    [Fact]
    public void The_key_of_a_built_instance_is_recoverable()
    {
        var pool = new TransientProviderPool<FakeTextProvider>();
        var key = Key(value: "specific");

        var instance = pool.GetOrAdd(key, () => new FakeTextProvider("fake"));

        Assert.True(pool.TryGetKey(instance, out var found));
        Assert.Equal(key, found);
    }

    [Fact]
    public void An_instance_the_pool_never_built_has_no_key()
    {
        var pool = new TransientProviderPool<FakeTextProvider>();

        Assert.False(pool.TryGetKey(new FakeTextProvider("fake"), out _));
    }

    [Fact]
    public void An_id_that_disagrees_with_the_slot_is_rejected()
    {
        var pool = new TransientProviderPool<FakeTextProvider>();

        var ex = Assert.Throws<ArgumentException>(() =>
            pool.GetOrAdd(Key("openai"), () => new FakeTextProvider("ollama")));

        Assert.Contains("ollama", ex.Message, StringComparison.Ordinal);
        Assert.Contains("openai", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Nothing_is_retained_so_retiring_reports_nothing_to_retire()
    {
        var pool = new TransientProviderPool<FakeTextProvider>();
        pool.GetOrAdd(Key(), () => new FakeTextProvider("fake"));

        Assert.False(pool.Retire(Key()));
        Assert.Equal(0, pool.RetireSlot("fake"));
        Assert.Equal(0, pool.Statistics.Live);
    }

    // The key record is weak: a held instance is a user's credential kept in memory after the call that needed it.
    [Fact]
    public void An_instance_its_callers_dropped_is_reclaimed_while_the_pool_lives()
    {
        var pool = new TransientProviderPool<FakeTextProvider>();
        var built = BuildAndDrop(pool);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(built.IsAlive);
        GC.KeepAlive(pool);

        [MethodImpl(MethodImplOptions.NoInlining)]   // no frame here may still hold the instance
        static WeakReference BuildAndDrop(TransientProviderPool<FakeTextProvider> pool) =>
            new(pool.GetOrAdd(Key(), () => new FakeTextProvider("fake")));
    }

    // Nothing is shared, so there is nothing to build once: a slow factory costs its own call and no other tenant's.
    [Fact]
    public void A_factory_still_running_holds_up_no_other_call()
    {
        var pool = new TransientProviderPool<FakeTextProvider>();
        FakeTextProvider? other = null;

        pool.GetOrAdd(Key(), () =>
        {
            var thread = new Thread(() => other = pool.GetOrAdd(Key(), () => new FakeTextProvider("fake")));
            thread.Start();
            Assert.True(thread.Join(GateWait), "a second call waited for this factory to return");
            return new FakeTextProvider("fake");
        });

        Assert.NotNull(other);
        Assert.Equal(2, pool.Statistics.Created);
    }

    // Swapping which strategy is registered must change REUSE and nothing else. RetireSlot("") is a caller
    // bug either way, so both throw — otherwise the same call is a loud failure or a silent no-op depending on
    // a startup line the call site cannot see.
    [Fact]
    public void A_blank_slot_is_rejected_exactly_as_the_reusing_strategy_rejects_it()
    {
        IProviderPool<FakeTextProvider> transient = new TransientProviderPool<FakeTextProvider>();
        IProviderPool<FakeTextProvider> bounded = new BoundedProviderPool<FakeTextProvider>();

        Assert.Throws<ArgumentException>(() => transient.RetireSlot("  "));
        Assert.Throws<ArgumentException>(() => bounded.RetireSlot("  "));
    }

    [Fact]
    public void Statistics_count_every_construction_and_never_a_reuse()
    {
        var pool = new TransientProviderPool<FakeTextProvider>();
        pool.GetOrAdd(Key(), () => new FakeTextProvider("fake"));
        pool.GetOrAdd(Key(), () => new FakeTextProvider("fake"));

        Assert.Equal(2, pool.Statistics.Created);
        Assert.Equal(0, pool.Statistics.Reused);
    }

    [Fact]
    public void A_throwing_factory_propagates()
    {
        var pool = new TransientProviderPool<FakeTextProvider>();

        Assert.Throws<InvalidOperationException>(() =>
            pool.GetOrAdd(Key(), () => throw new InvalidOperationException("bad config")));
    }
}
