using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Lyntai.Agents;
using Lyntai.Inference;
using Lyntai.Processes;
using Lyntai.Providers.Acp;
using Lyntai.Tests.Fakes;

namespace Lyntai.Tests.Providers;

/// <summary>An agent whose modes are a list of their own, set by <c>session/set_mode</c>, and whose answer to that set lists its options
/// (D423). The options need not state the mode, so their silence is no word on it, and a word against it still ends the turn.
/// SOURCE-DERIVED from the published protocol, played by <see cref="AcpPeer"/>.</summary>
public class AcpModeListTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    /// <summary>The peer, with its options listed in the answer to <c>session/set_mode</c> too, where the peer itself says nothing.</summary>
    private sealed class Restating(AcpPeer peer) : IProcessRunner
    {
        public bool CanPauseInactivity => peer.CanPauseInactivity;

        public string ResolveWorkingDirectory(string? requested) => peer.ResolveWorkingDirectory(requested);

        public IAsyncEnumerable<string> ExchangeLinesAsync(string command, IReadOnlyList<string> args, IAsyncEnumerable<string> stdinLines,
            TimeSpan? inactivityTimeout = null, TimeSpan? maxDuration = null, string? workingDirectory = null,
            IReadOnlyDictionary<string, string?>? environment = null, CancellationToken ct = default) =>
            Restate(peer.ExchangeLinesAsync(command, args, stdinLines, inactivityTimeout, maxDuration, workingDirectory, environment, ct), ct);

        public IAsyncEnumerable<string> ExchangeLinesAsync(string command, IReadOnlyList<string> args, IAsyncEnumerable<string> stdinLines,
            InactivityPause pause, TimeSpan? inactivityTimeout = null, TimeSpan? maxDuration = null, string? workingDirectory = null,
            IReadOnlyDictionary<string, string?>? environment = null, CancellationToken ct = default) =>
            Restate(peer.ExchangeLinesAsync(command, args, stdinLines, pause, inactivityTimeout, maxDuration, workingDirectory, environment, ct), ct);

        private async IAsyncEnumerable<string> Restate(IAsyncEnumerable<string> lines, [EnumeratorCancellation] CancellationToken ct)
        {
            await foreach (var line in lines.WithCancellation(ct)) yield return Answers("session/set_mode", line) ?? line;
        }

        private string? Answers(string method, string line)
        {
            var frame = JsonNode.Parse(line)!;
            if (frame["method"] is not null || frame["result"] is not { } result) return null;
            if (!peer.Written.Any(f => f["method"]?.ToString() == method && f["id"]!.ToString() == frame["id"]!.ToString())) return null;
            result["configOptions"] = peer.Options(peer);
            return frame.ToJsonString();
        }

        public Task<ProcessResult> RunAsync(string command, IReadOnlyList<string> args, string? stdin = null, TimeSpan? inactivityTimeout = null,
            TimeSpan? maxDuration = null, string? workingDirectory = null, IReadOnlyDictionary<string, string?>? environment = null,
            CancellationToken ct = default) => throw new NotSupportedException();

        public IAsyncEnumerable<string> StreamLinesAsync(string command, IReadOnlyList<string> args, string? stdin = null,
            TimeSpan? inactivityTimeout = null, TimeSpan? maxDuration = null, string? workingDirectory = null,
            IReadOnlyDictionary<string, string?>? environment = null, CancellationToken ct = default) => throw new NotSupportedException();
    }

    /// <summary>Modes <c>build</c> and <c>careful</c> on the list, a model and an effort in the options.</summary>
    private static AcpPeer Listing() => new()
    {
        Modes = p => p.ModeList(), Options = p => [p.ModelOption(), p.EffortOption()],
        OnPrompt = (p, frame) => p.Reply(frame, new JsonObject { ["stopReason"] = "end_turn" }),
    };

    private static AgentSessionOptions Careful(string? model = null, string? effort = null) =>
        new() { Prompt = "go", WorkingDirectory = TestPaths.TestScratchDir, ToolPolicy = AgentToolPolicy.Write, PermissionMode = "careful", Model = model, Effort = effort };

    private static AcpAgentSession Door(AcpPeer peer) => new(new Restating(peer), new LyntaiOptions(), "agent");

    private static async Task<List<AgentStreamEvent>> Turn(AcpPeer peer, AgentSessionOptions options) =>
        await Door(peer).StreamAsync(options).ToListAsync().AsTask().WaitAsync(Wait);

    private static async Task<List<AgentStreamEvent>> Turn(IAgentRun run, string words) =>
        await (await run.SendAsync(words)).Events.ToListAsync().AsTask().WaitAsync(Wait);

    private static void Notice(AcpPeer peer, string mode) =>
        peer.Update(new JsonObject { ["sessionUpdate"] = "current_mode_update", ["currentModeId"] = mode });

    [Theory]
    [InlineData("silent")]
    [InlineData("crossed")]        // the mode it was in, written before it read the set
    [InlineData("noticed")]        // the change is told beside the answer
    [InlineData("another option")] // the options hold something of the name whose words are none of the list's
    public async Task An_answer_that_lists_the_options_without_the_mode_takes_it(string how)
    {
        var peer = Listing();
        if (how == "another option")
            peer.Options = p => [AcpPeer.Select("mode", null, "fast", "fast", "slow"), p.ModelOption(), p.EffortOption()];
        peer.Take = (p, what, value) =>
        {
            if (how == "crossed" && what == "mode") Notice(p, p.Mode);
            p.Set(what, value);
            if (how == "noticed" && what == "mode") Notice(p, p.Mode);
        };

        var events = await Turn(peer, Careful(effort: "high"));

        Assert.Equal((ProviderVerdict.Ok, null), (Assert.IsType<SessionEnded>(events.Last()).Verdict, ((SessionEnded)events.Last()).Diagnostic));
        Assert.Equal(["careful/sky/high"], peer.Ran);
        Assert.Equal(["set_mode=careful", "effort=high"], peer.Sets);
        Assert.Equal("build", Assert.Single(events.OfType<AgentOffers>()).CurrentModeId);
        var now = Assert.Single(events.OfType<AgentSettingsChanged>()).Now;
        Assert.Equal("careful", now.CurrentModeId);
        Assert.Equal("high", now.Options.Single(o => o.Id == "effort").Current);
    }

    [Theory] // the prompt never runs in a mode the turn did not ask for
    [InlineData("option", "build")]          // the answer states the mode as an option too, and it did not move
    [InlineData("narrower option", "build")] // one that no longer offers the mode asked for
    [InlineData("new word", "plan")]         // one that stands at a mode the open did not list
    [InlineData("notice", "plan")]           // the answer says nothing of it, a notice before it did
    [InlineData("taken back", "build")]      // told taken, then left again
    [InlineData("later", "build")]           // left while the effort was set
    public async Task A_word_of_another_mode_ends_the_turn_before_the_prompt(string how, string instead)
    {
        var peer = Listing();
        string[] offered = how switch { "option" => ["build", "careful"], "narrower option" => ["build"], "new word" => ["build", "plan"], _ => [] };
        peer.Options = p => offered.Length > 0 && p.Sets.Any()
            ? [AcpPeer.Select("mode", "mode", instead, offered), p.ModelOption(), p.EffortOption()]
            : [p.ModelOption(), p.EffortOption()];
        peer.Take = (p, what, value) =>
        {
            if (what == "effort") p.Set(what, value);   // every set is answered yes, and only the mode is spoken against
            if (how == "taken back" && what == "mode") Notice(p, "careful");
            if (how == "later" ? what == "effort" : how is "notice" or "taken back") Notice(p, instead);
        };

        var ended = Assert.IsType<SessionEnded>((await Turn(peer, Careful(effort: "high"))).Last());

        Assert.Equal((ProviderVerdict.Unsupported, AgentProvider.OptionRefusedSubtype), (ended.Verdict, ended.Subtype));
        Assert.Contains("'careful'", ended.Diagnostic);
        Assert.Contains($"'{instead}'", ended.Diagnostic);
        Assert.Equal(AgentDelivery.NeverSent, ended.Failure!.Delivery);
        Assert.Equal(how == "later" ? ["set_mode=careful", "effort=high"] : ["set_mode=careful"], peer.Sets);
        Assert.Empty(peer.Ran);
    }

    [Theory] // a mode set through its option is that option's to answer, in whatever words the list of modes has
    [InlineData(false)] // the answer lists the option no more, which is no word on it
    [InlineData(true)]  // the option stands where it was and no longer offers the mode asked for
    public async Task A_mode_set_through_its_option_is_judged_by_that_option(bool stands)
    {
        var peer = Listing();
        peer.Modes = _ => new JsonObject { ["currentModeId"] = "plan", ["availableModes"] = new JsonArray(new JsonObject { ["id"] = "plan", ["name"] = "Plan" }) };
        peer.Options = p => !p.Sets.Any() ? [p.ModeOption(), p.ModelOption()] : stands ? [AcpPeer.Select("mode", "mode", "build", "build"), p.ModelOption()] : [p.ModelOption()];

        var ended = Assert.IsType<SessionEnded>((await Turn(peer, Careful())).Last());

        Assert.Equal(["mode=careful"], peer.Sets);
        Assert.Equal(stands ? AgentProvider.OptionRefusedSubtype : null, ended.Diagnostic is null ? null : ended.Subtype);
        Assert.Equal(stands ? [] : ["careful/sky/low"], peer.Ran);
    }

    [Theory] // what the answer does state is the agent's word, so a model it brought is set again and one it kept is not
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_model_is_read_from_the_answer_that_says_nothing_of_the_mode(bool brings)
    {
        var peer = Listing();
        peer.Model = "sea";
        peer.Take = (p, what, value) =>
        {
            p.Set(what, value);
            if (brings && what == "mode") p.Model = "sky";
        };

        await Turn(peer, Careful(model: "sea"));

        Assert.Equal(["careful/sea/low"], peer.Ran);
        Assert.Equal(brings ? ["set_mode=careful", "model=sea"] : ["set_mode=careful"], peer.Sets);
    }

    [Fact]
    public async Task A_run_reads_the_mode_it_was_set_to_until_the_agent_leaves_it_in_a_turn()
    {
        var peer = Listing();
        peer.OnPrompt = (p, frame) =>
        {
            p.Words("first");
            p.OptionsChanged();   // the same options, which say nothing of the mode
            p.Words("then");
            Notice(p, "build");
            p.Reply(frame, new JsonObject { ["stopReason"] = "end_turn" });
        };
        await using var run = await Door(peer).OpenRunAsync(Careful()).WaitAsync(Wait);
        Assert.Equal("careful", run.Offers?.CurrentModeId);

        var told = (await Turn(run, "go")).SkipWhile(e => e is not TextDelta).ToList();

        Assert.Equal("build", Assert.Single(told.OfType<AgentSettingsChanged>()).Now.CurrentModeId);
        Assert.IsType<AgentSettingsChanged>(told[2]);
        Assert.Equal("build", run.Offers?.CurrentModeId);
    }

    [Fact]
    public async Task A_mode_the_agent_leaves_between_turns_is_read_at_once_and_told_with_the_next()
    {
        var peer = Listing();
        await using var run = await Door(peer).OpenRunAsync(Careful()).WaitAsync(Wait);
        Assert.Equal(ProviderVerdict.Ok, Assert.IsType<SessionEnded>((await Turn(run, "one")).Last()).Verdict);
        Assert.Equal("careful", run.Offers?.CurrentModeId);

        Notice(peer, "build");
        var until = DateTime.UtcNow + Wait;
        while (run.Offers?.CurrentModeId != "build")
        {
            Assert.True(DateTime.UtcNow < until, "the run never read the mode");
            await Task.Delay(5);
        }

        Assert.Equal("build", Assert.Single((await Turn(run, "two")).OfType<AgentSettingsChanged>()).Now.CurrentModeId);
    }
}
