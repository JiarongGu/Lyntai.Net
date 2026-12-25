using Lyntai.Inference;
using Lyntai.Tests.Fakes;
using static Lyntai.Tests.Fakes.TestTimeouts;

namespace Lyntai.Tests.Inference;

/// <summary>The text router keys dead-host cooldown and concurrency admission on the CONFIGURATION a provider is
/// running under rather than on its id, so that several configurations of one backend can be live at once without
/// one tenant's rate limit benching every other tenant.
///
/// <para>The default (no delegate) path is asserted first and deliberately: an app that never opts in
/// benches by provider id.</para></summary>
public class RouterCooldownKeyTests
{
    private static TextRequest Request() => new() { Messages = [TextMessage.User("hi")] };

    private static FakeTextProvider Failing(ProviderVerdict verdict, string id = "openai")
    {
        var provider = new FakeTextProvider(id);
        provider.Replies.Enqueue(new TextResponse("nope", verdict));
        return provider;
    }

    private static TextRouter Router(
        IModelProvider provider, DeadHostTracker tracker, Func<IModelProvider, ProviderKey?>? configuration = null,
        IProviderAdmission? admission = null) =>
        new([provider], tracker, new LyntaiOptions(), configuration: configuration, admission: admission);

    private static List<ProviderCandidate> Candidates(params string[] ids) =>
        [.. ids.Select(id => new ProviderCandidate(id))];

    // The default: an app that never supplies a delegate benches by provider id.
    [Fact]
    public async Task Without_a_delegate_the_cooldown_key_is_still_the_provider_id()
    {
        var tracker = new DeadHostTracker(threshold: 1);
        var spare = new FakeTextProvider("ollama");
        var router = new TextRouter([Failing(ProviderVerdict.Failed), spare], tracker, new LyntaiOptions());

        await router.CompleteAsync(Candidates("openai", "ollama"), Request());

        Assert.True(tracker.IsDead("openai"));
        Assert.Single(spare.Calls);
    }

    // Two instances of the SAME backend id on different configurations must bench independently —
    // otherwise one tenant's exhausted quota takes out every other tenant.
    [Fact]
    public async Task A_configuration_delegate_separates_two_configurations_of_one_backend_id()
    {
        var tracker = new DeadHostTracker(threshold: 1);
        var cfgA = ProviderKey.For("openai").With("tenant", "a").Build();
        var cfgB = ProviderKey.For("openai").With("tenant", "b").Build();

        await Router(Failing(ProviderVerdict.RateLimited), tracker, _ => cfgA)
            .CompleteAsync(Candidates("openai"), Request());

        Assert.True(tracker.IsDead(cfgA.ToString()));
        Assert.False(tracker.IsDead(cfgB.ToString()));
        Assert.False(tracker.IsDead("openai"));
    }

    // A null return is what a container-composed provider yields, and must mean the default.
    [Fact]
    public async Task A_delegate_returning_null_falls_back_to_the_provider_id()
    {
        var tracker = new DeadHostTracker(threshold: 1);

        await Router(Failing(ProviderVerdict.RateLimited), tracker, _ => null)
            .CompleteAsync(Candidates("openai"), Request());

        Assert.True(tracker.IsDead("openai"));
    }

    // The limit must bound calls even though instances may be per-call.
    [Fact]
    public async Task Admission_bounds_concurrent_attempts_for_one_configuration()
    {
        var options = new ProviderAdmissionOptions();
        options.BySlot["openai"] = 1;
        var admission = new ProviderAdmission(options);
        var key = ProviderKey.For("openai").With("v", "a").Build();

        var backend = new GatedTextProvider("openai");
        var router = Router(backend, new DeadHostTracker(), _ => key, admission);

        var first = router.CompleteAsync(Candidates("openai"), Request());
        await backend.Entered.Task.WaitAsync(GateWait);   // first attempt is inside the provider
        var second = router.CompleteAsync(Candidates("openai"), Request());

        Assert.False(second.IsCompleted);                 // held at the gate, not at the backend
        Assert.Equal(1, backend.Concurrent);

        backend.Release();
        await first.WaitAsync(GateWait);
        // bounded deliberately: if the permit `first` took is ever leaked, this is the await that would
        // otherwise hang the whole run instead of failing (see GateWait)
        await second.WaitAsync(GateWait);
    }

    // Every permit taken must come back, or the gate is pinned for the life of the process. Asserting the
    // gate table is empty afterwards is the only check that catches a `return` that skipped the dispose.
    [Fact]
    public async Task Every_admitted_attempt_releases_its_permit()
    {
        var options = new ProviderAdmissionOptions();
        options.BySlot["openai"] = 1;
        var admission = new ProviderAdmission(options);
        var recording = new RecordingAdmission(admission);
        var key = ProviderKey.For("openai").With("v", "a").Build();

        // Refused surfaces: it returns from mid-attempt
        await Router(Failing(ProviderVerdict.Refused), new DeadHostTracker(), _ => key, recording)
            .CompleteAsync(Candidates("openai"), Request());

        Assert.Equal(key, Assert.Single(recording.Entered));   // it was admitted at all…
        Assert.Equal(1, recording.Released);                    // …and handed the permit back
        Assert.Equal(0, admission.GateCount);
        // and the gate still admits, which a leaked permit on a limit of 1 would prevent
        var next = admission.EnterAsync(key, CancellationToken.None);
        Assert.True(next.IsCompleted);
        (await next).Dispose();
    }

    // A provider that THROWS is the other path a `using` has to cover. The router is the trust boundary
    // (docs/DECISIONS.md D64), so the throw is classified into a verdict, and the permit must come back on
    // THAT path too — the release has to survive a catch block rather than an unwinding stack.
    [Fact]
    public async Task A_throwing_backend_still_releases_its_permit()
    {
        var options = new ProviderAdmissionOptions();
        options.BySlot["openai"] = 1;
        var admission = new ProviderAdmission(options);
        var recording = new RecordingAdmission(admission);
        var key = ProviderKey.For("openai").With("v", "a").Build();
        var throwing = new FakeTextProvider("openai") { CompleteThrow = new InvalidOperationException("backend blew up") };

        var reply = await Router(throwing, new DeadHostTracker(), _ => key, recording)
            .CompleteAsync(Candidates("openai"), Request());

        Assert.Equal(ProviderVerdict.Failed, reply.Verdict);    // classified, not propagated
        Assert.Contains("backend blew up", reply.Detail);
        Assert.Equal(key, Assert.Single(recording.Entered));   // it was admitted at all…
        Assert.Equal(1, recording.Released);                    // …and handed the permit back
        Assert.Equal(0, admission.GateCount);
        // and the gate still admits, which a leaked permit on a limit of 1 would prevent
        var next = admission.EnterAsync(key, CancellationToken.None);
        Assert.True(next.IsCompleted);
        (await next).Dispose();
    }

    // Identity by configuration and granularity by model are ORTHOGONAL, so they compose rather than one
    // replacing the other. The full table the two knobs produce:
    //   no delegate + Provider          -> "openai"
    //   no delegate + ProviderAndModel  -> "openai::gpt-5"        (covered by the router tests)
    //   delegate    + Provider          -> "openai#<fp12>"        (covered above)
    //   delegate    + ProviderAndModel  -> "openai#<fp12>::gpt-5" (this test)
    [Fact]
    public async Task The_delegate_composes_with_the_ProviderAndModel_cooldown_scope()
    {
        var tracker = new DeadHostTracker(threshold: 1);
        var options = new LyntaiOptions();
        options.Routing.CooldownScope = CooldownScope.ProviderAndModel;
        var cfg = ProviderKey.For("openai").With("tenant", "a").Build();

        var provider = new FakeTextProvider("openai");
        provider.Replies.Enqueue(new TextResponse("nope", ProviderVerdict.RateLimited));

        var router = new TextRouter([provider], tracker, options, configuration: _ => cfg);

        await router.CompleteAsync([new ProviderCandidate("openai", "gpt-5")],
            new TextRequest { Messages = [TextMessage.User("hi")] });

        Assert.True(tracker.IsDead($"{cfg}::gpt-5"));      // the configuration AND the model
        Assert.False(tracker.IsDead(cfg.ToString()));      // not the configuration alone
        Assert.False(tracker.IsDead("openai::gpt-5"));     // and never the bare provider id
    }

    // The LLM side gates completions the same way, and must return the permit on the fallback path too —
    // a RateLimited reply returns from the middle of the attempt, which is where a hand-rolled release goes
    // missing.
    [Fact]
    public async Task The_llm_router_releases_its_permit_on_the_fallback_path()
    {
        var options = new ProviderAdmissionOptions();
        options.BySlot["openai"] = 1;
        var admission = new ProviderAdmission(options);
        var recording = new RecordingAdmission(admission);
        var cfg = ProviderKey.For("openai").With("tenant", "a").Build();

        var provider = new FakeTextProvider("openai");
        provider.Replies.Enqueue(new TextResponse("nope", ProviderVerdict.RateLimited));

        var router = new TextRouter([provider], new DeadHostTracker(), new LyntaiOptions(),
            configuration: _ => cfg, admission: recording);

        await router.CompleteAsync([new ProviderCandidate("openai")],
            new TextRequest { Messages = [TextMessage.User("hi")] });

        Assert.Equal(cfg, Assert.Single(recording.Entered));   // it was admitted at all…
        Assert.Equal(1, recording.Released);                    // …and handed the permit back
        Assert.Equal(0, admission.GateCount);
    }

    // The documented asymmetry: streaming is NOT gated, because a stream holds a permit for the whole
    // response and the router cannot fall back after the first token. Pinning it here makes a later change
    // to that decision deliberate rather than accidental.
    [Fact]
    public async Task Streaming_is_deliberately_not_gated()
    {
        var options = new ProviderAdmissionOptions();
        options.BySlot["openai"] = 1;
        var admission = new ProviderAdmission(options);
        var recording = new RecordingAdmission(admission);
        var cfg = ProviderKey.For("openai").With("tenant", "a").Build();

        var router = new TextRouter([new FakeTextProvider("openai")], new DeadHostTracker(), new LyntaiOptions(),
            configuration: _ => cfg, admission: recording);

        var chunks = new List<TextChunk>();
        await foreach (var chunk in router.StreamAsync([new ProviderCandidate("openai")],
                           new TextRequest { Messages = [TextMessage.User("hi")] }))
        {
            // mid-stream the gate must be untouched — the stream never entered it
            Assert.Equal(0, admission.GateCount);
            chunks.Add(chunk);
        }

        Assert.NotEmpty(chunks);
        Assert.Empty(recording.Entered);   // never entered, rather than entered and released
        Assert.Equal(0, admission.GateCount);
    }

}
