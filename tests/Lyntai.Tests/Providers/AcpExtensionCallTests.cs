using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lyntai.Agents;
using Lyntai.Inference;
using Lyntai.Processes;
using Lyntai.Providers.Acp;
using Lyntai.Tests.Fakes;

namespace Lyntai.Tests.Providers;

/// <summary>What a host does with an agent's own methods beside the protocol (D426): it reads the agent's notices in their place, asks the
/// agent something of its own, and has the answer in the same session. The vendor, "acme", is invented: its shapes are a STAND-IN for a
/// notice that says the model answered, one that says a tool server is ready, and a request that asks what fills the session.</summary>
public class AcpExtensionCallTests
{
    internal const string Answered = "_acme.dev/session_notice", Info = "_acme.dev/session/info";
    internal static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    /// <summary>What a host writes for a vendor: every notice of its own, passed on whole.</summary>
    internal sealed class AcmeReader : IAcpExtensionReader
    {
        public AcpUpdateReading? ReadNotification(string method, JsonElement parameters, TimeProvider time) =>
            method.StartsWith("_acme.dev/", StringComparison.Ordinal)
                ? new AcpUpdateReading([new AcpExtensionNotification(method, parameters)]) { KeepsFailure = true }
                : null;
    }

    internal static AgentSessionOptions Asking(string? model = null) =>
        new() { Prompt = "go", WorkingDirectory = TestPaths.TestScratchDir, ToolPolicy = AgentToolPolicy.Write, Model = model };

    private static AcpAgentSession Door(AcpPeer peer, IAcpExtensionReader? reader = null) =>
        new(peer, new LyntaiOptions(), "agent", extensions: [reader ?? new AcmeReader()], listedModelsOnly: true);

    private static async Task<IAcpAgentRun> Open(AcpPeer peer) =>
        Assert.IsAssignableFrom<IAcpAgentRun>(await Door(peer).OpenRunAsync(Asking()).WaitAsync(Wait));

    private static string Notice(string method, string parameters = """{"sessionId":"s1"}""") =>
        $$"""{"jsonrpc":"2.0","method":"{{method}}","params":{{parameters}}}""";

    private static AcpExtensionRequest AskInfo(IAgentRun run) => new(Info, new JsonObject { ["sessionId"] = run.SessionId });

    private static Task<JsonNode> Asked(AcpPeer peer, string method = Info) => peer.Wrote(f => f["method"]?.ToString() == method);

    private static async Task<List<AgentStreamEvent>> Read(AgentRunTurn turn) => await turn.Events.ToListAsync().AsTask().WaitAsync(Wait);

    // the events in order, by what matters here
    private static string Told(AgentStreamEvent evt) => evt switch
    {
        TextDelta words => words.Text,
        AcpExtensionNotification notice => notice.Method,
        AcpExtensionReply reply => "reply:" + reply.Request.Method,
        _ => evt.GetType().Name,
    };

    // ── the agent's own notices ──────────────────────────────────────────────

    [Fact]
    public async Task A_notice_of_the_vendors_own_is_told_in_its_place()
    {
        var peer = new AcpPeer
        {
            OnPrompt = (p, _) =>
            {
                p.Words("before");
                p.Say(Notice(Answered, """{"sessionId":"s1","update":{"kind":"answered"}}"""), Notice("_other.dev/news"));
                p.Words("after");
                p.EndTurn();
            },
        };
        await using var run = await Open(peer);

        var events = await Read(await run.SendAsync("go"));

        Assert.Equal(["before", Answered, "after"], events.Where(e => e is TextDelta or AcpExtensionNotification).Select(Told));
        Assert.Equal("""{"sessionId":"s1","update":{"kind":"answered"}}""", events.OfType<AcpExtensionNotification>().Single().Parameters.GetRawText());
        // one no reader knows is counted, as before
        Assert.Equal(["_other.dev/news"], Assert.IsType<SessionEnded>(events[^1]).Unread.Select(u => u.Subtype));
    }

    [Fact] // a host waits for a tool server before its first prompt, so what came during the open cannot wait for a turn
    public async Task A_notice_with_no_turn_running_is_told_beside_the_turns_from_the_first_line_on()
    {
        var peer = new AcpPeer { OnPrompt = (p, _) => p.EndTurn() };
        peer.Say(Notice("_acme.dev/setup", "null"));
        peer.OnOpened = p => p.Say(Notice("_acme.dev/server", """{"name":"notes","status":"ready"}"""));
        await using var run = await Open(peer);

        await using var beside = run.BetweenTurns.GetAsyncEnumerator();
        Assert.True(await beside.MoveNextAsync().AsTask().WaitAsync(Wait));
        Assert.Equal("_acme.dev/setup", Told(beside.Current));
        Assert.True(await beside.MoveNextAsync().AsTask().WaitAsync(Wait));
        Assert.Equal("ready", ((AcpExtensionNotification)beside.Current).Parameters.GetProperty("status").GetString());

        // told once: the turn after it does not tell it again
        Assert.DoesNotContain(await Read(await run.SendAsync("go")), e => e is AcpExtensionNotification);
    }

    [Fact]
    public async Task A_one_turn_session_tells_a_notice_too()
    {
        var peer = new AcpPeer
        {
            OnPrompt = (p, _) =>
            {
                p.Words("before");
                p.Say(Notice(Answered));
                p.EndTurn();
            },
        };

        var events = await Door(peer).StreamAsync(Asking()).ToListAsync().AsTask().WaitAsync(Wait);

        Assert.Equal(["before", Answered, "SessionEnded"], events.Select(Told).TakeLast(3));
    }

    private sealed class LimitReader : IAcpExtensionReader
    {
        public AcpUpdateReading? ReadNotification(string method, JsonElement parameters, TimeProvider time) =>
            method == "_acme.dev/limit" ? new AcpUpdateReading(Failure: new AgentFailure(AgentFailureKind.Limit, "acme.limit")) : null;
    }

    [Fact]
    public async Task A_failure_a_notice_states_is_read_with_the_turns_own()
    {
        var peer = new AcpPeer
        {
            OnPrompt = (p, frame) => p.Say(Notice("_acme.dev/limit"),
                $$$"""{"jsonrpc":"2.0","id":{{{frame["id"]}}},"error":{"code":-32603,"message":"Internal error"}}"""),
        };

        var ended = Assert.IsType<SessionEnded>(await Door(peer, new LimitReader()).StreamAsync(Asking()).LastAsync().AsTask().WaitAsync(Wait));

        Assert.Equal(AgentFailureKind.Limit, ended.Failure!.Kind);
    }

    // ── the host's own requests ──────────────────────────────────────────────

    [Fact] // the case the seam is for: the agent says its model answered, the host asks what fills the session, and the answer is the turn's
    public async Task An_answer_to_the_hosts_request_is_told_in_the_turn_that_runs_and_ends_nothing()
    {
        var peer = new AcpPeer { OnPrompt = (p, _) => { p.Words("done"); p.Say(Notice(Answered)); } };
        await using var run = await Open(peer);
        var turn = await run.SendAsync("go");
        var told = new List<AgentStreamEvent>();
        Task<AcpExtensionReply>? asked = null;
        AcpExtensionRequest? request = null;

        await foreach (var evt in turn.Events)
        {
            told.Add(evt);
            if (evt is not AcpExtensionNotification) continue;
            asked = run.RequestAsync(request = AskInfo(run));
            var frame = await Asked(peer);
            Assert.Equal("""{"sessionId":"s1"}""", frame["params"]!.ToJsonString());
            peer.Reply(frame, new JsonObject { ["used"] = 18389 });
            peer.Words("and more");
            peer.EndTurn();
        }

        Assert.Equal(["done", Answered, "reply:" + Info, "and more", "SessionEnded"], told.Select(Told).TakeLast(5));
        var reply = told.OfType<AcpExtensionReply>().Single();
        Assert.Same(request, reply.Request);
        Assert.Same(reply, await asked!.WaitAsync(Wait));
        Assert.Equal(18389, reply.Result!.Value.GetProperty("used").GetInt32());
        Assert.Equal("doneand more", Assert.IsType<SessionEnded>(told[^1]).FinalText);
    }

    [Fact]
    public async Task What_is_asked_and_prompted_is_written_in_the_order_it_was_called()
    {
        var peer = new AcpPeer { OnPrompt = (p, _) => p.EndTurn() };
        await using var run = await Open(peer);

        var first = run.RequestAsync(new("_acme.dev/one"));
        var turn = run.SendAsync("go");
        var second = run.RequestAsync(new("_acme.dev/two"));

        peer.Reply(await Asked(peer, "_acme.dev/two"), []);
        peer.Reply(await Asked(peer, "_acme.dev/one"), []);
        await Task.WhenAll(first, second).WaitAsync(Wait);
        Assert.Equal(["_acme.dev/one", "session/prompt", "_acme.dev/two"], peer.Methods.TakeLast(3));
        Assert.False((await Asked(peer, "_acme.dev/one")).AsObject().ContainsKey("params"));
        Assert.Equal(ProviderVerdict.Ok, (await (await turn).Ended.WaitAsync(Wait)).Verdict);
    }

    [Fact] // the last turn may have ended before its answer came
    public async Task An_answer_with_no_turn_running_is_told_beside_the_turns()
    {
        var peer = new AcpPeer();
        await using var run = await Open(peer);

        var asked = run.RequestAsync(AskInfo(run));
        peer.Reply(await Asked(peer), []);

        var reply = await asked.WaitAsync(Wait);
        Assert.Same(reply, await run.BetweenTurns.FirstAsync().AsTask().WaitAsync(Wait));
    }

    [Theory] // each is the agent's answer as it gave it, and only an error is one
    [InlineData("""{"error":{"code":-32601,"message":"method not found"}}""", null, """{"code":-32601,"message":"method not found"}""")]
    [InlineData("""{"result":null}""", "null", null)]
    [InlineData("""{"result":["a"],"error":null}""", """["a"]""", null)]
    [InlineData("{}", null, null)]
    public async Task What_the_agent_answers_is_the_reply(string answer, string? result, string? error)
    {
        var peer = new AcpPeer();
        await using var run = await Open(peer);
        var asked = run.RequestAsync(AskInfo(run));

        var frame = JsonNode.Parse(answer)!;
        frame["jsonrpc"] = "2.0";
        frame["id"] = (await Asked(peer))["id"]!.DeepClone();
        peer.Say(frame.ToJsonString());

        var reply = await asked.WaitAsync(Wait);
        Assert.Equal((result, error), (reply.Result?.GetRawText(), reply.Error?.GetRawText()));
        Assert.Equal(result is null && error is null, reply.Unanswered is not null);
    }

    // ── cancelling, stopping, ending ─────────────────────────────────────────

    [Fact]
    public async Task A_request_given_up_ends_alone_and_its_late_answer_is_told_nowhere()
    {
        var peer = new AcpPeer();
        await using var run = await Open(peer);
        var turn = await run.SendAsync("go");
        using var enough = new CancellationTokenSource();
        var given = run.RequestAsync(AskInfo(run), enough.Token);
        var frame = await Asked(peer);

        enough.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => given.WaitAsync(Wait));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.RequestAsync(new("_acme.dev/unsent"), enough.Token));
        peer.Reply(frame, []);
        peer.Words("still here");
        peer.EndTurn();

        var events = await Read(turn);
        Assert.Equal(["still here", "SessionEnded"], events.Select(Told).TakeLast(2));
        Assert.DoesNotContain(events, e => e is AcpExtensionReply);
        Assert.DoesNotContain("session/cancel", peer.Methods);
        Assert.DoesNotContain("_acme.dev/unsent", peer.Methods);
    }

    [Fact] // the stop is the turn's, and the request is the run's
    public async Task A_stop_ends_the_turn_and_leaves_the_request_to_be_answered()
    {
        var peer = new AcpPeer();
        await using var run = await Open(peer);
        var turn = await run.SendAsync("go");
        var asked = run.RequestAsync(AskInfo(run));

        Assert.True(await run.StopAsync());
        await peer.Wrote(f => f["method"]?.ToString() == "session/cancel");
        Assert.Equal(["session/prompt", Info, "session/cancel"], peer.Methods.TakeLast(3));
        peer.EndTurn("cancelled");
        Assert.Equal(AgentRunSubtypes.Cancelled, (await turn.Ended.WaitAsync(Wait)).Subtype);
        Assert.False(asked.IsCompleted);

        peer.Reply(await Asked(peer), []);
        Assert.NotNull((await asked.WaitAsync(Wait)).Result);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_runs_end_answers_every_request_and_completes_what_is_beside_the_turns(bool disposed)
    {
        var peer = new AcpPeer();
        await using var run = await Open(peer);
        var asked = run.RequestAsync(AskInfo(run));
        await Asked(peer);

        if (disposed) await run.DisposeAsync();
        else peer.Exit();

        var reply = await asked.WaitAsync(Wait);
        Assert.Equal((null, null), (reply.Result, reply.Error));
        Assert.NotNull(reply.Unanswered);
        await run.Ended.WaitAsync(Wait);
        Assert.Empty(await run.BetweenTurns.ToListAsync().AsTask().WaitAsync(Wait));
        Assert.NotNull((await run.RequestAsync(AskInfo(run)).WaitAsync(Wait)).Unanswered);
    }

    // ── what the agent said of itself ────────────────────────────────────────

    [Fact]
    public async Task The_handshakes_answers_are_the_hosts_to_read()
    {
        var peer = new AcpPeer { Capabilities = new JsonObject { ["_meta"] = new JsonObject { ["acme.dev/info"] = true } } };
        await using var run = await Open(peer);

        Assert.True(run.InitializeResult!.Value.GetProperty("agentCapabilities").GetProperty("_meta").GetProperty("acme.dev/info").GetBoolean());
        Assert.Equal("s1", run.OpenResult!.Value.GetProperty("sessionId").GetString());
    }

    [Theory] // a run that is over from the start is asked the same way
    [InlineData("nowhere", true)]   // the agent lists no such model, so its answers were read
    [InlineData(null, false)]       // refused before a spawn
    public async Task A_run_that_never_opened_answers_too(string? model, bool spawned)
    {
        var options = Asking(model);
        var run = Assert.IsAssignableFrom<IAcpAgentRun>(
            await Door(new AcpPeer()).OpenRunAsync(spawned ? options : options with { ResumeToken = " " }).WaitAsync(Wait));

        Assert.True(run.Ended.IsCompleted);
        Assert.Equal(spawned, run.InitializeResult is not null);
        Assert.NotNull((await run.RequestAsync(new(Info)).WaitAsync(Wait)).Unanswered);
        Assert.Empty(await run.BetweenTurns.ToListAsync().AsTask().WaitAsync(Wait));
    }

    [Theory] // the protocol's own methods carry the door's state
    [InlineData("session/prompt")]
    [InlineData("acme.dev/info")]
    [InlineData("_session/steering")]
    [InlineData(" ")]
    public void A_method_that_is_no_extensions_is_refused_where_it_is_written(string method) =>
        Assert.Throws<ArgumentException>(() => new AcpExtensionRequest(method));
}

/// <summary>The same over a real process, the scripted stand-in (<c>devtools/scripts/acp-stub.mjs</c>, marker <c>VENDOR_TURN</c>): what
/// crosses its stdio, and that the process is gone when the run is.</summary>
[Collection(AcpStandIn.Collection)]
public class AcpExtensionProcessTests
{
    [Fact]
    public async Task A_request_crosses_a_real_process_and_the_process_goes_with_the_run()
    {
        var wait = AcpExtensionCallTests.Wait;
        var log = Path.Combine(TestPaths.TestScratchDir, $"acp-{Guid.NewGuid():N}.jsonl");
        var session = new AcpAgentSession(new ProcessRunner(), new LyntaiOptions(),
            $"node \"{Path.Combine(TestPaths.DevtoolsDir("scripts"), "acp-stub.mjs")}\"",
            environment: new Dictionary<string, string?> { ["LYNTAI_ACP_STUB_LOG"] = log }, extensions: [new AcpExtensionCallTests.AcmeReader()]);
        try
        {
            var run = Assert.IsAssignableFrom<IAcpAgentRun>(await session.OpenRunAsync(AcpExtensionCallTests.Asking()).WaitAsync(wait));
            var pid = 0;
            AcpExtensionReply? reply = null;

            // the script ends this turn only once it was asked
            await foreach (var evt in (await run.SendAsync("VENDOR_TURN")).Events)
            {
                if (evt is AcpExtensionNotification notice)
                {
                    pid = notice.Parameters.GetProperty("pid").GetInt32();
                    _ = run.RequestAsync(new(AcpExtensionCallTests.Info, new JsonObject { ["sessionId"] = run.SessionId }));
                }
                else if (evt is AcpExtensionReply told) reply = told;
            }

            Assert.Equal(18389, reply!.Result!.Value.GetProperty("used").GetInt32());
            using var agent = Process.GetProcessById(pid);
            Assert.False(agent.HasExited);

            var unanswered = run.RequestAsync(new("_acme.dev/never"));
            await run.DisposeAsync().AsTask().WaitAsync(wait);

            Assert.NotNull((await unanswered.WaitAsync(wait)).Unanswered);
            Assert.True(agent.WaitForExit(wait));
            var sent = File.ReadAllLines(log).Select(line => JsonNode.Parse(line)!["method"]!.ToString());
            Assert.Equal(["initialize", "session/new", "session/prompt", AcpExtensionCallTests.Info, "_acme.dev/never"], sent);
        }
        finally
        {
            File.Delete(log);
        }
    }
}
