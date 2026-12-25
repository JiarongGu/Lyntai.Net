using Lyntai.Inference;
using Lyntai.Tests.Fakes;
using Microsoft.Extensions.DependencyInjection;

namespace Lyntai.Tests.Inference;

/// <summary>The router factories: a router is built PER CALL over the provider set the caller chose, while
/// the bookkeeping it routes against — the dead-host tracker, the limiter, the ledger, the admission table —
/// is injected once and shared by every router handed out.
///
/// <para>That split is the whole point. A consumer that hand-builds a router per call also rebuilds its
/// tracker per call, so a failing backend can never actually be benched; the tests below pin both halves,
/// and the instance overload pins that an app which never touches the pool keys on the provider id.</para></summary>
public class RouterFactoryTests
{
    private static TextRequest Request() => new() { Messages = [TextMessage.User("hi")] };

    private static ProviderKey Key(string value, string slot = "openai") =>
        ProviderKey.For(slot).With("v", value).Build();

    // every remaining constructor parameter is optional: no logging, no live routes, no admission
    private static TextRouterFactory Factory(
        IProviderPool<IModelProvider> pool, DeadHostTracker? tracker = null) =>
        new(pool, tracker ?? new DeadHostTracker(), new LyntaiOptions());

    private static FakeTextProvider Failing(ProviderVerdict verdict, int times = 1)
    {
        var provider = new FakeTextProvider("openai");
        for (var i = 0; i < times; i++) provider.Replies.Enqueue(new TextResponse("nope", verdict));
        return provider;
    }

    [Fact]
    public async Task The_pooled_overload_routes_over_the_pooled_instance()
    {
        var pool = new BoundedProviderPool<IModelProvider>();
        var factory = Factory(pool);
        var backend = new FakeTextProvider("openai");

        var router = factory.For([new ProviderRegistration<IModelProvider>(Key("a"), () => backend)]);
        var reply = await router.CompleteAsync([new ProviderCandidate("openai")], Request());

        Assert.Equal(ProviderVerdict.Ok, reply.Verdict);
        Assert.Single(backend.Calls);
        Assert.Equal(1, pool.Statistics.Created);   // a single registration is not tripped by the duplicate check
    }

    [Fact]
    public void The_pooled_overload_reuses_across_calls()
    {
        var pool = new BoundedProviderPool<IModelProvider>();
        var factory = Factory(pool);
        var built = 0;

        for (var i = 0; i < 3; i++)
            factory.For([new ProviderRegistration<IModelProvider>(Key("a"), () =>
            {
                built++;
                return new FakeTextProvider("openai");
            })]);

        Assert.Equal(1, built);
    }

    // Rebuilding the router per call must NOT reset the bench.
    [Fact]
    public async Task Cooldown_survives_a_router_rebuilt_on_every_call()
    {
        var pool = new BoundedProviderPool<IModelProvider>();
        var tracker = new DeadHostTracker(threshold: 2);
        var factory = Factory(pool, tracker);

        var failing = Failing(ProviderVerdict.Failed, times: 2);

        for (var i = 0; i < 2; i++)
        {
            Assert.False(tracker.IsDead(Key("a").ToString()));   // one strike short, so the second call is what benches
            var router = factory.For([new ProviderRegistration<IModelProvider>(Key("a"), () => failing)]);
            await router.CompleteAsync([new ProviderCandidate("openai")], Request());
        }

        Assert.True(tracker.IsDead(Key("a").ToString()));
    }

    // Two configurations of one id must bench independently.
    [Fact]
    public async Task Two_configurations_of_one_backend_bench_independently()
    {
        var pool = new BoundedProviderPool<IModelProvider>();
        var tracker = new DeadHostTracker(threshold: 1);
        var factory = Factory(pool, tracker);

        var failing = Failing(ProviderVerdict.RateLimited);

        var router = factory.For([new ProviderRegistration<IModelProvider>(Key("cfg-a"), () => failing)]);
        await router.CompleteAsync([new ProviderCandidate("openai")], Request());

        Assert.True(tracker.IsDead(Key("cfg-a").ToString()));
        Assert.False(tracker.IsDead(Key("cfg-b").ToString()));
        Assert.False(tracker.IsDead("openai"));       // never the bare id when a configuration is known
    }

    // The container-composed path: keyed on the id, no pool involved.
    [Fact]
    public async Task The_instance_overload_keys_cooldown_on_the_provider_id()
    {
        var pool = new BoundedProviderPool<IModelProvider>();
        var tracker = new DeadHostTracker(threshold: 1);

        var router = Factory(pool, tracker).For([(IModelProvider)Failing(ProviderVerdict.RateLimited)]);
        await router.CompleteAsync([new ProviderCandidate("openai")], Request());

        Assert.True(tracker.IsDead("openai"));
        Assert.Equal(0, pool.Statistics.Created);
    }

    // ---- one call = one caller's provider set ----------------------------------------------------------

    // Every instance built for a slot reports that slot as its Id, and a router resolves candidates by id
    // with first-match-wins. Two configurations of one id in ONE call therefore leave the second built,
    // pooled and unreachable — silently. Fail at the call that made the mistake instead.
    [Fact]
    public void Two_registrations_sharing_a_slot_in_one_call_throw_and_name_it()
    {
        var pool = new BoundedProviderPool<IModelProvider>();
        var factory = Factory(pool);

        var error = Assert.Throws<ArgumentException>(() => factory.For([
            new ProviderRegistration<IModelProvider>(Key("cfg-a"), () => new FakeTextProvider("openai")),
            new ProviderRegistration<IModelProvider>(Key("cfg-b"), () => new FakeTextProvider("openai")),
        ]));

        Assert.Contains("openai", error.Message);
        Assert.Equal("providers", error.ParamName);
        Assert.Equal(0, pool.Statistics.Created);   // rejected before anything was built or pooled
    }

    // Ids are matched case-insensitively everywhere else, so a slot that differs only in case is the SAME
    // backend and must be rejected too — a case-sensitive check would let the same shadowing through.
    [Fact]
    public void Slots_differing_only_in_case_are_the_same_backend_and_throw()
    {
        var pool = new BoundedProviderPool<IModelProvider>();

        var error = Assert.Throws<ArgumentException>(() => Factory(pool).For([
            new ProviderRegistration<IModelProvider>(Key("cfg-a", "openai"), () => new FakeTextProvider("openai")),
            new ProviderRegistration<IModelProvider>(Key("cfg-b", "OpenAI"), () => new FakeTextProvider("OpenAI")),
        ]));

        Assert.Contains("OpenAI", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, pool.Statistics.Created);
    }

    [Fact]
    public async Task Distinct_slots_in_one_call_still_compose_normally()
    {
        var pool = new BoundedProviderPool<IModelProvider>();
        var factory = Factory(pool);
        var primary = new FakeTextProvider("openai");
        var secondary = new FakeTextProvider("ollama");

        var router = factory.For([
            new ProviderRegistration<IModelProvider>(Key("cfg", "openai"), () => primary),
            new ProviderRegistration<IModelProvider>(Key("cfg", "ollama"), () => secondary),
        ]);
        var reply = await router.CompleteAsync([new ProviderCandidate("ollama")], Request());

        Assert.Equal(ProviderVerdict.Ok, reply.Verdict);
        Assert.Single(secondary.Calls);
        Assert.Empty(primary.Calls);
        Assert.Equal(2, pool.Statistics.Created);
    }

    // The instance overload never touches the pool, so it is not subject to the check at all — a caller
    // that hands over two same-id instances is describing a DI collection, which de-duplicates by
    // first-wins.
    [Fact]
    public async Task The_instance_overload_is_not_subject_to_the_duplicate_check()
    {
        var first = new FakeTextProvider("openai");
        var second = new FakeTextProvider("openai");

        var router = Factory(new BoundedProviderPool<IModelProvider>()).For([first, (IModelProvider)second]);
        var reply = await router.CompleteAsync([new ProviderCandidate("openai")], Request());

        Assert.Equal(ProviderVerdict.Ok, reply.Verdict);
        Assert.Single(first.Calls);
        Assert.Empty(second.Calls);
    }

    // ---- the container-composed path -------------------------------------------------------------------

    // The front door's decorator order is load-bearing: the limiter sits INSIDE the budget, so a
    // call refused for spend never consumes a permit. With only one permit available, the discriminator is
    // the verdict of the second call — Refused if the budget is outermost, RateLimited if the order flipped.
    [Fact]
    public async Task The_rate_limiter_sits_inside_the_budget_so_a_refused_call_keeps_its_permit()
    {
        var backend = new FakeTextProvider("hosted");
        backend.Replies.Enqueue(new TextResponse("ok", ProviderVerdict.Ok, new TextUsage(1, 1, CostUsd: 5.0)));
        var services = new ServiceCollection();
        services.AddLyntai(cfg => cfg
            .AddProvider(_ => backend)
            .UseDefaultCandidates("hosted")
            .AddUsageBudget(budget => budget.MaxCostUsd = 1.0)
            .AddRateLimit(limits =>
            {
                limits.PermitsPerSecond = 1;      // one permit, and no refill inside a test's microseconds
                limits.Burst = 1;
                limits.MaxWait = TimeSpan.Zero;   // over the rate = refused immediately, never queued
            }));
        using var sp = services.BuildServiceProvider();
        var client = sp.GetRequiredService<ITextClient>();

        var first = await client.CompleteAsync(Request());
        var second = await client.CompleteAsync(Request());

        Assert.Equal(ProviderVerdict.Ok, first.Verdict);           // spent the only permit, and 5.0
        Assert.Equal(ProviderVerdict.Refused, second.Verdict);     // NOT RateLimited — the budget refused first
        Assert.Contains("cost budget", second.Detail);
        Assert.Single(backend.Calls);
    }

    // An Add* runs inside the configure callback, BEFORE AddLyntai registers the options-built tracker. A
    // TryAddSingleton<DeadHostTracker>() in one would win and silently swap in the defaults, discarding the
    // configured threshold, cooldown and logger for every kind — with no other test noticing.
    [Fact]
    public void The_shared_tracker_still_comes_from_LyntaiOptions()
    {
        var services = new ServiceCollection();
        services.AddLyntai(cfg =>
        {
            cfg.Options.DeadHostThreshold = 1;   // the default is 3
            cfg.AddProvider(_ => new FakeTextProvider("hosted"));
        });
        using var sp = services.BuildServiceProvider();

        var tracker = sp.GetRequiredService<DeadHostTracker>();
        tracker.RecordFailure("hosted");

        Assert.True(tracker.IsDead("hosted"));   // one failure benches only at the CONFIGURED threshold
    }
}
