using System.Text.Json.Nodes;
using Lyntai.Agents;
using Lyntai.Inference;
using Lyntai.Providers.Acp;
using Lyntai.Tests.Fakes;

namespace Lyntai.Tests.Providers;

/// <summary>What a host may rely on of an ACP session whatever agent is behind it (D423): the settings that run are the ones asked for, a
/// leave is given once, to the session and the turn that asked, and everything the agent changes is told in its place. Every frame is
/// SOURCE-DERIVED from the published protocol, played by <see cref="AcpPeer"/>.</summary>
public class AcpSessionSemanticsTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    private sealed class Approver(Func<AcpPermissionRequest, CancellationToken, Task<AcpPermissionAnswer>> decide) : IAcpPermissionApprover
    {
        private readonly List<AcpPermissionRequest> _seen = [];

        public List<AcpPermissionRequest> Seen
        {
            get
            {
                lock (_seen) return [.. _seen];
            }
        }

        public Task<AcpPermissionAnswer> ApproveAsync(AcpPermissionRequest request, CancellationToken ct = default)
        {
            lock (_seen) _seen.Add(request);
            return decide(request, ct);
        }

        public static Approver Answering(AcpPermissionAnswer answer) => new((_, _) => Task.FromResult(answer));

        public static Approver Holding(Task<AcpPermissionAnswer> answer) => new((_, _) => answer);
    }

    private static AgentSessionOptions Asking(string? mode = null, string? model = null, string? effort = null, AgentToolPolicy policy = AgentToolPolicy.Write) =>
        new() { Prompt = "go", WorkingDirectory = TestPaths.TestScratchDir, ToolPolicy = policy, PermissionMode = mode, Model = model, Effort = effort };

    private static AcpAgentSession Door(AcpPeer peer, IAcpPermissionApprover? approver = null) =>
        new(peer, new LyntaiOptions(), "agent", permissionApprover: approver);

    private static async Task<List<AgentStreamEvent>> Turn(AcpPeer peer, AgentSessionOptions options, IAcpPermissionApprover? approver = null) =>
        await Door(peer, approver).StreamAsync(options).ToListAsync().AsTask().WaitAsync(Wait);

    private static Task<IAgentRun> Open(AcpPeer peer, AgentSessionOptions options, IAcpPermissionApprover? approver = null) =>
        Door(peer, approver).OpenRunAsync(options).WaitAsync(Wait);

    private static SessionEnded Ended(IEnumerable<AgentStreamEvent> events) => Assert.IsType<SessionEnded>(events.Last());

    private static readonly Action<AcpPeer, JsonNode> Ends = (peer, frame) => peer.Reply(frame, new JsonObject { ["stopReason"] = "end_turn" });

    private static async Task Until(Func<bool> condition)
    {
        var until = DateTime.UtcNow + Wait;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, "the condition never held");
            await Task.Delay(5);
        }
    }

    // ── the settings that run ────────────────────────────────────────────────

    [Theory] // the mode's own model replaces the session's, and an older agent says nothing of it in its answer
    [InlineData("sky")]
    [InlineData("sea")]   // the open already held the model asked for, which the mode then takes away
    public async Task A_mode_that_brings_a_model_of_its_own_does_not_take_the_place_of_the_model_asked_for(string opensOn)
    {
        var peer = new AcpPeer
        {
            Model = opensOn, OnPrompt = Ends, Modes = p => p.ModeList(), Options = p => [p.ModelOption(), p.EffortOption()],
            Take = (p, what, value) =>
            {
                p.Set(what, value);
                if (what == "mode") (p.Model, p.Effort) = ("sky", "low");
            },
        };

        var ended = Ended(await Turn(peer, Asking("careful", "sea", "high")));

        Assert.Equal(ProviderVerdict.Ok, ended.Verdict);
        Assert.Equal(["careful/sea/high"], peer.Ran);
        Assert.Equal(["set_mode=careful", "model=sea", "effort=high"], peer.Sets);
    }

    [Fact] // the protocol's newer way, where the mode is an option beside the model
    public async Task A_mode_that_is_a_config_option_is_set_as_one()
    {
        var peer = new AcpPeer { OnPrompt = Ends };

        var ended = Ended(await Turn(peer, Asking("careful", "sea", "high")));

        Assert.Equal(ProviderVerdict.Ok, ended.Verdict);
        Assert.Equal(["careful/sea/high"], peer.Ran);
        Assert.Equal(["mode=careful", "model=sea", "effort=high"], peer.Sets);
    }

    [Fact] // the efforts a session offers are its model's, so they are read after the model is set
    public async Task An_effort_only_the_asked_model_offers_is_set()
    {
        var peer = new AcpPeer
        {
            OnPrompt = Ends, Options = p => p.Model == "sea" ? [p.ModelOption(), p.EffortOption()] : [p.ModelOption()],
        };

        var ended = Ended(await Turn(peer, Asking(model: "sea", effort: "high")));

        Assert.Equal(ProviderVerdict.Ok, ended.Verdict);
        Assert.Equal(["build/sea/high"], peer.Ran);
    }

    [Fact] // a category is optional in the protocol
    public async Task An_option_that_states_no_category_is_known_by_its_usual_id()
    {
        var peer = new AcpPeer
        {
            OnPrompt = Ends,
            Options = p => [AcpPeer.Select("mode", null, p.Mode, "build", "careful"), AcpPeer.Select("model", null, p.Model, "sky", "sea"), AcpPeer.Select("reasoning_effort", null, p.Effort, "low", "high")],
        };

        var ended = Ended(await Turn(peer, Asking("careful", "sea", "high")));

        Assert.Equal(ProviderVerdict.Ok, ended.Verdict);
        Assert.Equal(["careful/sea/high"], peer.Ran);
    }

    [Fact] // a session of another protocol version is not one an option was refused on
    public async Task An_agent_of_another_protocol_version_is_no_refused_option()
    {
        var peer = new AcpPeer { ProtocolVersion = 2 };

        var ended = Ended(await Turn(peer, Asking()));

        Assert.Equal(ProviderVerdict.Unsupported, ended.Verdict);
        Assert.NotEqual(AgentProvider.OptionRefusedSubtype, ended.Subtype);
        Assert.Equal(["initialize"], peer.Methods);
    }

    // ── a leave ──────────────────────────────────────────────────────────────

    [Theory] // one refusal never becomes a rule the agent keeps
    [InlineData("deny")]
    [InlineData("throws")]
    [InlineData("null")]
    [InlineData("invents")]
    [InlineData("read-only")]
    public async Task A_refusal_never_picks_an_option_that_refuses_for_good(string how)
    {
        var approver = how switch
        {
            "throws" => new Approver((_, _) => throw new InvalidOperationException("the dialog broke")),
            "null" => new Approver((_, _) => Task.FromResult<AcpPermissionAnswer>(null!)),
            "invents" => Approver.Answering(AcpPermissionAnswer.Choose("something else")),
            _ => Approver.Answering(AcpPermissionAnswer.Deny),
        };
        var peer = new AcpPeer { OnPrompt = (p, _) => p.Ask("p1", kinds: ["allow_always", "reject_always"]) };
        await using var run = await Open(peer, Asking(policy: how == "read-only" ? AgentToolPolicy.ReadOnly : AgentToolPolicy.Write), approver);

        await run.SendAsync("go");

        Assert.Equal("cancelled", await peer.Answered("p1"));
    }

    [Theory] // another session's request is nobody's here to give, with an approver or without one
    [InlineData("ses_other", true)]
    [InlineData("ses_other", false)]
    [InlineData(null, true)]
    public async Task A_request_of_a_session_this_is_not_is_cancelled_and_never_put_to_the_approver(string? session, bool asks)
    {
        var approver = Approver.Answering(AcpPermissionAnswer.Approve);
        var peer = new AcpPeer { OnPrompt = (p, _) => p.Ask("p1", session: session) };
        await using var run = await Open(peer, Asking(), asks ? approver : null);

        await run.SendAsync("go");

        Assert.Equal("cancelled", await peer.Answered("p1"));
        Assert.Empty(approver.Seen);
    }

    [Fact]
    public async Task A_request_that_comes_after_a_stop_is_cancelled_and_never_put_to_the_approver()
    {
        var approver = Approver.Holding(new TaskCompletionSource<AcpPermissionAnswer>().Task);
        var peer = new AcpPeer { OnPrompt = (p, _) => p.Ask("held") };
        await using var run = await Open(peer, Asking(), approver);
        await run.SendAsync("go");
        await Until(() => approver.Seen.Count == 1);

        Assert.True(await run.StopAsync());
        peer.Ask("late", call: "c2");

        Assert.Equal("cancelled", await peer.Answered("held"));
        Assert.Equal("cancelled", await peer.Answered("late"));
        Assert.Single(approver.Seen);
    }

    [Fact] // the call belonged to the turn the person stopped: no later turn of the agent's own begins with it
    public async Task A_request_for_a_stopped_turns_call_is_cancelled_after_the_turn_has_ended_too()
    {
        var approver = Approver.Answering(AcpPermissionAnswer.Approve);
        var peer = new AcpPeer
        {
            OnPrompt = (p, _) => p.Update(new JsonObject { ["sessionUpdate"] = "tool_call", ["toolCallId"] = "c1", ["title"] = "del drafts", ["kind"] = "execute", ["status"] = "pending" }),
        };
        await using var run = await Open(peer, Asking(), approver);
        var turn = await run.SendAsync("go");
        await foreach (var evt in turn.Events)
        {
            if (evt is not ToolCall) continue;
            Assert.True(await run.StopAsync());
            peer.EndTurn("cancelled");
        }

        peer.Ask("late", call: "c1");

        Assert.Equal("cancelled", await peer.Answered("late"));
        Assert.Empty(approver.Seen);
    }

    [Fact] // the turn is over, the agent is not: a request left without an answer would hang it
    public async Task A_request_still_held_when_its_turn_ends_is_answered_cancelled()
    {
        var approver = Approver.Holding(new TaskCompletionSource<AcpPermissionAnswer>().Task);
        var peer = new AcpPeer { OnPrompt = (p, _) => p.Ask("held") };
        await using var run = await Open(peer, Asking(), approver);
        var turn = await run.SendAsync("go");
        await Until(() => approver.Seen.Count == 1);

        peer.EndTurn();
        await turn.Ended.WaitAsync(Wait);

        Assert.Equal("cancelled", await peer.Answered("held"));
    }

    [Theory] // no turn runs until the settings are made, so there is nothing to give leave for
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_request_made_while_the_session_is_being_opened_is_cancelled(bool asks)
    {
        var approver = Approver.Answering(AcpPermissionAnswer.Approve);
        var peer = new AcpPeer { OnOpened = p => p.Ask("early"), OnPrompt = Ends, Options = p => [p.ModelOption()] };

        // the model is set after the open, so the request is read while the settings are being made
        await Turn(peer, Asking(model: "sea"), asks ? approver : null);

        Assert.Equal("cancelled", await peer.Answered("early"));
        Assert.Empty(approver.Seen);
    }

    [Theory] // an answer covers the one call, so an agent that offers only a lasting one is given none
    [InlineData("approve", "allow_always", "cancelled")]
    [InlineData("choose", "allow_always", "allow_always")]
    [InlineData("cancel", "reject_once", "cancelled")]
    public async Task Only_a_named_option_outlasts_the_call(string how, string offered, string answered)
    {
        var approver = Approver.Answering(how switch
        {
            "approve" => AcpPermissionAnswer.Approve, "cancel" => AcpPermissionAnswer.Cancel, _ => AcpPermissionAnswer.Choose(offered),
        });
        var peer = new AcpPeer { OnPrompt = (p, _) => p.Ask("p1", kinds: [offered]) };
        await using var run = await Open(peer, Asking(), approver);

        await run.SendAsync("go");

        Assert.Equal(answered, await peer.Answered("p1"));
    }

    [Fact] // the approver is called beside the stream, so only the event says what came before the question
    public async Task A_request_put_to_the_approver_has_its_place_among_the_events()
    {
        var approver = Approver.Answering(AcpPermissionAnswer.Approve);
        var peer = new AcpPeer
        {
            OnPrompt = (p, frame) =>
            {
                p.Words("first");
                p.Ask("p1");
                p.Words("then");
                p.Reply(frame, new JsonObject { ["stopReason"] = "end_turn" });
            },
        };

        var events = await Turn(peer, Asking(), approver);

        var asked = Assert.Single(events.OfType<PermissionRequested>());
        Assert.Equal("c1", asked.CallId);
        Assert.Equal(asked.RequestId, Assert.Single(approver.Seen).RequestId);
        Assert.Equal(["first", "then"], events.OfType<TextDelta>().Select(t => t.Text));
        Assert.Equal(events.FindIndex(e => e is TextDelta) + 1, events.IndexOf(asked));
    }

    [Fact] // the person may have said yes as it went, so nobody can say the call was not made
    public async Task A_process_that_goes_while_a_request_is_held_leaves_the_delivery_uncertain()
    {
        var approver = Approver.Holding(new TaskCompletionSource<AcpPermissionAnswer>().Task);
        var peer = new AcpPeer { OnPrompt = (p, _) => p.Ask("p1") };
        await using var run = await Open(peer, Asking(), approver);
        var turn = await run.SendAsync("go");
        await Until(() => approver.Seen.Count == 1);

        peer.Exit();

        Assert.Equal(AgentDelivery.Uncertain, (await turn.Ended.WaitAsync(Wait)).Failure!.Delivery);
    }

    [Fact] // an announced child is this session's own work, and the host is told which of them asks
    public async Task A_childs_request_names_the_child_and_stands_in_its_stream()
    {
        var approver = Approver.Answering(AcpPermissionAnswer.Approve);
        var peer = new AcpPeer
        {
            OnPrompt = (p, frame) =>
            {
                p.Update(new JsonObject { ["sessionUpdate"] = "subagent_spawned", ["subagentSessionId"] = "kid" });
                p.Update(new JsonObject { ["sessionUpdate"] = "current_mode_update", ["currentModeId"] = "careful" }, "kid");
                p.Ask("p1", session: "kid");
                p.Reply(frame, new JsonObject { ["stopReason"] = "end_turn" });
            },
        };
        var door = new AcpAgentSession(peer, new LyntaiOptions(), "agent", permissionApprover: approver, childSessions: AcpChildSessions.ClaudeAgentAcp);

        var events = await door.StreamAsync(Asking()).ToListAsync().AsTask().WaitAsync(Wait);

        Assert.Equal("kid", Assert.Single(approver.Seen).SessionId);
        Assert.IsType<PermissionRequested>(Assert.Single(events.OfType<ChildSessionUpdate>(), u => u.ChildSessionId == "kid").Event);
        Assert.DoesNotContain(events, e => e is AgentSettingsChanged);   // a child's mode is not the session's
    }

    // ── what the agent says of its settings and its cost ─────────────────────

    [Fact]
    public async Task A_turn_is_told_the_settings_its_sets_made()
    {
        var peer = new AcpPeer { OnPrompt = Ends };

        var events = await Turn(peer, Asking("careful", "sea"));

        Assert.Equal("build", Assert.Single(events.OfType<AgentOffers>()).CurrentModeId);
        var now = Assert.Single(events.OfType<AgentSettingsChanged>()).Now;
        Assert.Equal("careful", now.CurrentModeId);
        Assert.Equal("sea", now.Options.Single(o => o.Category == "model").Current);
        Assert.True(events.FindIndex(e => e is AgentSettingsChanged) < events.FindIndex(e => e is SessionStarted));
    }

    [Fact]
    public async Task A_mode_the_agent_leaves_is_told_in_its_place_and_one_it_only_repeats_is_not()
    {
        var peer = new AcpPeer
        {
            Modes = p => p.ModeList(),
            OnPrompt = (p, frame) =>
            {
                p.OptionsChanged();   // the same settings again
                p.Words("first");
                p.Mode = "careful";
                p.Update(new JsonObject { ["sessionUpdate"] = "current_mode_update", ["currentModeId"] = "careful" });
                p.OptionsChanged();   // the same change, in the other place
                p.Words("then");
                p.Reply(frame, new JsonObject { ["stopReason"] = "end_turn" });
            },
        };

        var events = await Turn(peer, Asking());

        var changed = Assert.Single(events.OfType<AgentSettingsChanged>());
        Assert.Equal("careful", changed.Now.CurrentModeId);
        Assert.Equal(events.FindIndex(e => e is TextDelta) + 1, events.IndexOf(changed));
    }

    [Fact] // no stream is open then, and a host that promised a mode must still learn it was left
    public async Task What_changes_between_turns_is_read_on_the_run_at_once_and_told_with_the_next_turn()
    {
        var peer = new AcpPeer { OnPrompt = Ends };
        await using var run = await Open(peer, Asking());
        await (await run.SendAsync("one")).Ended.WaitAsync(Wait);
        Assert.Equal("build", run.Offers!.CurrentModeId);

        foreach (var (mode, cost) in new[] { ("careful", 0.25), ("build", 0.5), ("careful", 0.75) })
        {
            peer.Mode = mode;
            peer.OptionsChanged();
            peer.Update(new JsonObject { ["sessionUpdate"] = "usage_update", ["cost"] = new JsonObject { ["amount"] = cost, ["currency"] = "USD" } });
        }

        peer.Update(new JsonObject { ["sessionUpdate"] = "async_task_spawned", ["asyncTaskId"] = "mark" });
        await Until(() => run.Offers!.CurrentModeId == "careful");
        await Task.Delay(50);
        var events = await (await run.SendAsync("two")).Events.ToListAsync().AsTask().WaitAsync(Wait);

        Assert.Equal("careful", Assert.Single(events.OfType<AgentSettingsChanged>()).Now.CurrentModeId);
        Assert.Equal(new SessionCost(0.75m, "USD"), Assert.Single(events.OfType<SessionCost>()));
    }

    [Fact] // each is the whole session's so far, in the agent's own figures
    public async Task The_cost_the_agent_states_is_told_as_it_states_it()
    {
        var peer = new AcpPeer
        {
            OnPrompt = (p, frame) =>
            {
                p.Update(new JsonObject { ["sessionUpdate"] = "usage_update", ["used"] = 10, ["size"] = 100, ["cost"] = new JsonObject { ["amount"] = 0.0125, ["currency"] = "USD" } });
                p.Update(new JsonObject { ["sessionUpdate"] = "usage_update", ["used"] = 20, ["size"] = 100, ["cost"] = new JsonObject { ["amount"] = "much" } });
                p.Reply(frame, new JsonObject { ["stopReason"] = "end_turn" });
            },
        };

        var events = await Turn(peer, Asking());

        Assert.Equal(new SessionCost(0.0125m, "USD"), Assert.Single(events.OfType<SessionCost>()));
        Assert.Equal(2, events.OfType<ContextReading>().Count());
    }

    [Theory]
    [InlineData("Debugger attached.")]
    [InlineData("[1,2]")]
    public async Task A_line_that_is_no_message_is_told_in_its_place(string line)
    {
        var peer = new AcpPeer
        {
            OnPrompt = (p, frame) =>
            {
                p.Words("first");
                p.Say(line);
                p.Reply(frame, new JsonObject { ["stopReason"] = "end_turn" });
            },
        };
        await using var run = await Open(peer, Asking());

        var events = await (await run.SendAsync("go")).Events.ToListAsync().AsTask().WaitAsync(Wait);

        Assert.Equal([new TextDelta("first"), new UnreadLine(line)], events.Where(e => e is TextDelta or UnreadLine));
        Assert.Equal(ProviderVerdict.Ok, Ended(events).Verdict);
    }

    // ── the sets, where the agent says something else ────────────────────────

    [Fact] // some modes belong to one model
    public async Task A_mode_only_the_asked_model_offers_is_set_and_the_model_stands_after_it()
    {
        var peer = new AcpPeer
        {
            OnPrompt = Ends,
            Options = p => [AcpPeer.Select("mode", "mode", p.Mode, p.Model == "sea" ? ["build", "careful"] : ["build"]), p.ModelOption()],
        };

        var ended = Ended(await Turn(peer, Asking("careful", "sea")));

        Assert.Equal(ProviderVerdict.Ok, ended.Verdict);
        Assert.Equal(["careful/sea/low"], peer.Ran);
        Assert.Equal(["model=sea", "mode=careful"], peer.Sets);
    }

    [Theory] // the prompt never runs in a mode the turn did not ask for
    [InlineData(true)]   // the agent answers its mode set and says it is in another
    [InlineData(false)]  // the model's set takes the mode away again
    public async Task A_mode_the_agent_did_not_keep_ends_the_turn_before_the_prompt(bool atOnce)
    {
        var peer = new AcpPeer { OnPrompt = Ends };
        if (atOnce)
        {
            peer.Modes = p => p.ModeList();
            peer.Options = _ => [];
            peer.Take = (p, _, _) => p.Update(new JsonObject { ["sessionUpdate"] = "current_mode_update", ["currentModeId"] = "plan" });
        }
        else
            peer.Take = (p, what, value) =>
            {
                p.Set(what, value);
                if (what == "model") p.Mode = "build";
            };

        var ended = Ended(await Turn(peer, Asking("careful", atOnce ? null : "sea")));

        Assert.Equal(ProviderVerdict.Unsupported, ended.Verdict);
        Assert.Equal(AgentProvider.OptionRefusedSubtype, ended.Subtype);
        Assert.Contains("careful", ended.Diagnostic);
        Assert.Empty(peer.Ran);
    }

    [Fact] // written before the agent read the set, so it is no answer to it
    public async Task An_old_statement_that_crosses_a_set_does_not_refuse_it()
    {
        var peer = new AcpPeer
        {
            OnPrompt = Ends, Modes = p => p.ModeList(), Options = p => [p.ModelOption()],
            Take = (p, what, value) =>
            {
                p.Update(new JsonObject { ["sessionUpdate"] = "current_mode_update", ["currentModeId"] = p.Mode });
                p.OptionsChanged();
                p.Set(what, value);
            },
        };

        var ended = Ended(await Turn(peer, Asking("careful", "sea")));

        Assert.Equal(ProviderVerdict.Ok, ended.Verdict);
        Assert.Equal(["careful/sea/low"], peer.Ran);
    }

    [Theory] // an unlisted id is the agent's to take, unless the host says otherwise
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_model_the_agent_does_not_list_is_asked_of_it_unless_the_door_takes_listed_ones_only(bool listedOnly)
    {
        var peer = new AcpPeer { OnPrompt = Ends };
        var door = new AcpAgentSession(peer, new LyntaiOptions(), "agent", listedModelsOnly: listedOnly);

        var ended = Ended(await door.StreamAsync(Asking("careful", "cloud")).ToListAsync().AsTask().WaitAsync(Wait));

        Assert.Equal(listedOnly ? ProviderVerdict.Unsupported : ProviderVerdict.Ok, ended.Verdict);
        Assert.Equal(listedOnly ? [] : ["mode=careful", "model=cloud"], peer.Sets);
        if (listedOnly) Assert.Equal("acp.model.not-offered", ended.Failure!.By);
    }

    // ── what the host hands in ───────────────────────────────────────────────

    [Fact] // a runner of another machine spells its own paths, and this one's rules would make another of it
    public async Task The_directory_is_the_runners_own_in_the_open_and_in_the_spawn()
    {
        var peer = new AcpPeer { OnPrompt = Ends, Resolves = asked => asked ?? "/root" };

        await Turn(peer, Asking() with { WorkingDirectory = "/home/me/garden" });

        Assert.Equal("/home/me/garden", (await peer.Wrote(f => f["method"]?.ToString() == "session/new"))["params"]!["cwd"]!.ToString());
        Assert.Equal("/home/me/garden", peer.WorkingDirectory);
    }

    [Fact]
    public async Task An_image_goes_beside_the_words_where_the_agent_takes_one()
    {
        var peer = new AcpPeer { OnPrompt = Ends, Capabilities = new JsonObject { ["promptCapabilities"] = new JsonObject { ["image"] = true } } };
        await using var run = await Open(peer, Asking());
        Assert.True(run.TakesImages);

        var turn = await run.SendAsync(new AgentPrompt("what is this") { Images = [new TextAttachment("image/png", [1, 2, 3])] });
        Assert.Equal(ProviderVerdict.Ok, (await turn.Ended.WaitAsync(Wait)).Verdict);
        var remote = await run.SendAsync(new AgentPrompt("and this") { Images = [new TextAttachment("image/png", Uri: "https://example.com/a.png")] });

        Assert.Equal(AgentRunSubtypes.ImagesUnavailable, (await remote.Ended).Subtype);
        var prompt = Assert.Single(peer.Written, f => f["method"]?.ToString() == "session/prompt")["params"]!["prompt"]!;
        Assert.Equal("""[{"type":"text","text":"what is this"},{"type":"image","mimeType":"image/png","data":"AQID"}]""", prompt.ToJsonString());
    }

    [Fact] // dropping it would let the agent answer about something it never saw
    public async Task An_image_the_agent_does_not_take_refuses_the_prompt()
    {
        var peer = new AcpPeer();
        await using var run = await Open(peer, Asking());

        var ended = await (await run.SendAsync(new AgentPrompt("what is this") { Images = [new TextAttachment("image/png", [1])] })).Ended.WaitAsync(Wait);

        Assert.False(run.TakesImages);
        Assert.Equal(AgentRunSubtypes.ImagesUnavailable, ended.Subtype);
        Assert.Equal(AgentDelivery.NeverSent, ended.Failure!.Delivery);
        Assert.DoesNotContain("session/prompt", peer.Methods);
    }

    [Fact]
    public async Task A_run_opened_without_a_container_keeps_the_doors_own_refusals()
    {
        var peer = new AcpPeer { OnPrompt = Ends };

        var refused = await Door(peer).OpenRunAsync(Asking() with { DisallowedTools = ["Bash"] });
        await Assert.ThrowsAsync<ArgumentException>(() => Door(peer).OpenRunAsync(Asking(), new AgentRunOptions { WokenTurnQuiet = TimeSpan.Zero }));

        Assert.Equal(AgentProvider.OptionRefusedSubtype, (await refused.Ended).Subtype);
        Assert.Null(refused.Offers);
        Assert.Equal(0, peer.Spawns);
    }

    [Fact]
    public async Task The_hosts_servers_and_meta_reach_the_open_as_given()
    {
        var meta = new JsonObject { ["host"] = new JsonObject { ["seat"] = 3 } };
        var peer = new AcpPeer { OnPrompt = Ends, Capabilities = new JsonObject { ["mcpCapabilities"] = new JsonObject { ["http"] = true, ["sse"] = true } } };
        var door = new AcpAgentSession(peer, new LyntaiOptions(), "agent", sessionMeta: meta);
        meta["host"]!["seat"] = 4;   // the host's object is its own again

        await door.StreamAsync(Asking() with
        {
            McpServers =
            [
                AgentMcpServer.Http("notes", "https://example.com/mcp", "t") with { Headers = new Dictionary<string, string> { ["X-Room"] = "blue" } },
                AgentMcpServer.Sse("old", "https://example.com/sse"),
            ],
        }).ToListAsync().AsTask().WaitAsync(Wait);

        var open = (await peer.Wrote(f => f["method"]?.ToString() == "session/new"))["params"]!;
        Assert.Equal("""{"host":{"seat":3}}""", open["_meta"]!.ToJsonString());
        Assert.Equal(
            """[{"type":"http","name":"notes","url":"https://example.com/mcp","headers":[{"name":"Authorization","value":"Bearer t"},{"name":"X-Room","value":"blue"}]},{"type":"sse","name":"old","url":"https://example.com/sse","headers":[]}]""",
            open["mcpServers"]!.ToJsonString());
    }

    [Fact] // the host counts the stop's time, and the dispose that ends it is the library's to bound
    public async Task An_infinite_grace_leaves_a_stop_to_the_host_and_still_bounds_the_dispose()
    {
        var time = new ManualTimeProvider();
        var peer = new AcpPeer { Leaves = false };
        var run = await new AcpAgentSession(peer, new LyntaiOptions(), "agent", time: time, cancelGrace: Timeout.InfiniteTimeSpan).OpenRunAsync(Asking());
        await run.SendAsync("go");

        Assert.True(await run.StopAsync());
        time.Advance(TimeSpan.FromHours(1));
        await Task.Delay(50);
        Assert.False(run.Ended.IsCompleted);
        Assert.False(peer.Killed);

        var gone = run.DisposeAsync().AsTask();
        await Until(() =>
        {
            time.Advance(AcpAgentSession.DefaultCancelGrace);
            return gone.IsCompleted;
        });
        Assert.True(peer.Killed);
        Assert.Equal(AgentRunSubtypes.Disposed, (await run.Ended).Subtype);
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(50 * 24 * 3600)]
    public void A_grace_no_timer_counts_is_refused_when_the_door_is_made(int seconds) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new AcpAgentSession(new AcpPeer(), new LyntaiOptions(), "agent", cancelGrace: TimeSpan.FromSeconds(seconds)));
}
