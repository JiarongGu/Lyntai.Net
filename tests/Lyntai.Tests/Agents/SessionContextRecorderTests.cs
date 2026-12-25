using Lyntai.Agents;
using Lyntai.Inference;
using Lyntai.Tests.Fakes;

namespace Lyntai.Tests.Agents;

/// <summary>What of a turn's stream is kept: the calls as they begin and end, the list of what is left, the last words and how the turn
/// ended; and what is not. Scripted events, a list for a store.</summary>
public class SessionContextRecorderTests
{
    private static async Task<SessionContext> Record(SessionContext before, IEnumerable<AgentStreamEvent> events, bool stop = false, string by = "claude")
    {
        var kept = new Kept(before, by);
        foreach (var e in events) await kept.Recorder.AddAsync(e);
        if (stop) await kept.Recorder.StopAsync();
        return kept.Context;
    }

    private sealed class Kept
    {
        public Kept(SessionContext? before = null, string by = "claude")
        {
            Context = before ?? SessionContext.Empty;
            Recorder = new("hall", new AgentConversationSource(by, "cli"), Context, 2000, note =>
            {
                Context = Context.Append(note, SessionContextAuthor.Agent);
                return Task.FromResult(Context.Entries[^1]);
            });
        }

        public SessionContext Context { get; private set; }
        public SessionContextRecorder Recorder { get; }
    }

    private static Task<SessionContext> Record(params AgentStreamEvent[] events) => Record(SessionContext.Empty, events);

    private static SessionEnded Ended(string? text = null) => new(ProviderVerdict.Ok, false, "success", null, text, null);

    private static string[] Steps(SessionContext c) => [.. c.Live.Where(e => e.Kind == SessionContextKind.Step).Select(e => (e.Unfinished ? "?" : "") + e.Text)];

    [Fact]
    public async Task A_call_is_kept_when_it_begins_and_its_answer_takes_its_place_whatever_order_answers_come_in()
    {
        var begun = await Record(new ToolCall("Bash", "{\"c\":1}", "a"));
        Assert.Equal(["?Bash {\"c\":1}"], Steps(begun));

        var c = await Record(new ToolCall("Read", "{}", "a"), new ToolCall("Edit", "{}", "b"), new ToolCall("Send", "{}", "c"),
            new ToolResult("b", "denied", true), new ToolResult("a", "fine", false));

        Assert.Equal(["?Send {}", "Edit {} -> failed: denied", "Read {} -> fine"], Steps(c));
        Assert.Equal(["a", "Read"], new[] { c.Live[^1].Reference, c.Live[^1].Subject });
    }

    [Fact] // the prompt protocol of a model with no tool calls of its own names none
    public async Task A_call_with_no_id_is_answered_by_the_next_result_with_none()
    {
        var c = await Record(new ToolCall("Bash", "{}"), new ToolResult(null, "one", false), new ToolCall("Bash", "{}"));

        Assert.Equal(["Bash {} -> one", "?Bash {}"], Steps(c));
    }

    [Fact]
    public async Task An_answer_whose_call_was_not_seen_is_kept_as_that()
    {
        Assert.Equal(["(a call whose start was not seen) -> late"], Steps(await Record(new ToolResult("z", "late", false))));
    }

    [Fact] // the protocol door hands on its update whole; a reader needs the title, what was given and what was said
    public async Task A_protocol_agents_call_reads_as_its_title_its_input_and_its_text()
    {
        var c = await Record(
            new ToolCall("execute", """{"sessionUpdate":"tool_call","toolCallId":"c1","title":"Send letters","kind":"execute","status":"pending","rawInput":{"to":"all"}}""", "c1"),
            new ToolResult("c1", """{"toolCallId":"c1","status":"completed","content":[{"type":"content","content":{"type":"text","text":"sent, job 4"}}]}""", false),
            new ToolCall("execute", """{"toolCallId":"c2","title":"Run script"}""", "c2"),
            new ToolResult("c2", """{"toolCallId":"c2","status":"failed","rawOutput":{"exit_code":1}}""", true),
            new ToolCall("read", """{"toolCallId":"c3","title":"Look"}""", "c3"),
            new ToolResult("c3", """{"toolCallId":"c3","status":"completed"}""", false));

        Assert.Equal(["Send letters {\"to\":\"all\"} -> sent, job 4", "Run script -> failed: {\"exit_code\":1}", "Look -> answered with nothing"], Steps(c));
    }

    [Fact]
    public async Task The_list_of_what_is_left_is_kept_when_it_changes_and_a_turn_without_one_leaves_it()
    {
        PlanUpdated Plan(PlanEntryStatus hall) => new([new PlanEntry("print", PlanEntryStatus.Completed), new PlanEntry("book the\nhall", hall)]);
        var one = await Record(Plan(PlanEntryStatus.Pending), Plan(PlanEntryStatus.Pending), Ended("ok"));
        Assert.Equal("[x] print\n[ ] book the hall", Assert.Single(one.Entries, e => e.Kind == SessionContextKind.Plan).Text);

        var two = await Record(one, [new TextDelta("Mei."), Ended()]);
        Assert.Single(two.Live, e => e.Kind == SessionContextKind.Plan);

        var three = await Record(two, [Plan(PlanEntryStatus.InProgress), new PlanUpdated([])]);
        Assert.Equal("[x] print\n[~] book the hall", Assert.Single(three.Live, e => e.Kind == SessionContextKind.Plan).Text);
    }

    [Fact]
    public async Task The_hosts_own_list_is_not_replaced_by_an_agents()
    {
        var before = SessionContext.Empty.Append(new(SessionContextKind.Plan, "[ ] call Mei"), SessionContextAuthor.Host);

        var c = await Record(before, [new PlanUpdated([new PlanEntry("x", null)])]);

        Assert.Equal(["[ ] call Mei", "[?] x"], c.Live.Select(e => e.Text));
    }

    [Theory]
    [InlineData("the answer", "early", "the answer")]
    [InlineData(null, "after the tool", "after the tool")]
    [InlineData(null, null, "(the turn ended without a word)")]
    public async Task The_last_words_are_the_ends_own_else_what_was_said_after_the_last_tool(string? final, string? streamed, string expected)
    {
        var c = await Record([new TextDelta("before"), new ToolCall("Read", "{}", "a"), new ToolResult("a", "ok", false),
            .. streamed is null ? Array.Empty<AgentStreamEvent>() : [new TextDelta(streamed)], Ended(final)]);

        var last = c.Entries[^1];
        Assert.Equal((SessionContextKind.Standing, expected, false), (last.Kind, last.Text, last.Unfinished));
    }

    [Fact]
    public async Task A_failed_turn_says_so_and_never_repeats_the_diagnostic()
    {
        var c = await Record(new Thinking("secret reasoning"), new TextDelta("half"),
            new SessionEnded(ProviderVerdict.RateLimited, true, null, "s-1", null, "stderr with a token") { Failure = new AgentFailure(AgentFailureKind.Limit, "test") });

        var e = Assert.Single(c.Entries);
        Assert.Equal(("half\n(the turn failed: limit)", true, "s-1"), (e.Text, e.Unfinished, e.Conversation!.SessionId));
    }

    [Fact]
    public async Task A_stream_that_stops_is_kept_as_stopped_and_one_that_ended_is_not_ended_twice()
    {
        var stopped = await Record(SessionContext.Empty, [new SessionStarted("s-1"), new TextDelta("half")], stop: true);
        Assert.Equal("half\n(the turn was stopped before it ended)", Assert.Single(stopped.Entries).Text);

        var ended = await Record(SessionContext.Empty, [Ended("ok"), new AgentTaskEnded("t", "completed"), new ToolCall("late", "{}", "z")], stop: true);
        Assert.Equal("ok", Assert.Single(ended.Entries).Text);
    }

    [Fact]
    public async Task A_retried_attempts_words_replace_the_failed_ones_and_a_frame_that_only_carries_an_id_does_not()
    {
        var retried = await Record(new SessionStarted("s-1"), new TextDelta("first"), new SessionStarted("s-1"), new TextDelta("second"), Ended());
        Assert.Equal("second", retried.Entries[^1].Text);

        var renamed = await Record(new SessionStarted("s-1"), new TextDelta("so far"), new SessionStarted("s-2") { Announced = false }, Ended());
        Assert.Equal(("so far", "s-2"), (renamed.Entries[^1].Text, renamed.Entries[^1].Conversation!.SessionId));
    }

    [Fact]
    public async Task A_subagents_words_and_tools_are_its_own_and_the_call_that_spawned_it_is_kept()
    {
        var c = await Record(new TextDelta("the answer"), new ToolCall("Task", "{}", "spawn"),
            new TextDelta("child aloud") { ParentCallId = "spawn" }, new ToolCall("Read", "{}", "c1") { ParentCallId = "spawn" },
            new ToolResult("c1", "boom", true) { ParentCallId = "spawn" }, new ToolResult("spawn", "done", false), new TextDelta("last words"), Ended());

        Assert.Equal(["Task {} -> done"], Steps(c));
        Assert.Equal("last words", c.Entries[^1].Text);
    }

    // ── the application's own tools, told by the agent and by the application ───────────────────────

    /// <summary>How each kind of agent words a call of the application's <c>book</c>, whose arguments are <c>{"day":7}</c>.</summary>
    public static TheoryData<string, string> Wordings => new()
    {
        { "mcp__hall__book", """{ "day": 7 }""" },                                                                  // the claude CLI
        { "mcp_tool_call", """{"id":"i","type":"mcp_tool_call","server":"hall","tool":"book","arguments":{"day":7}}""" },   // codex exec
        { "execute", """{"toolCallId":"x","title":"mcp__hall__book","rawInput":{"day":7}}""" },                    // protocol agents
        { "execute", """{"toolCallId":"x","title":"hall: book","rawInput":{"day":7}}""" },
        { "execute", """{"toolCallId":"x","title":"Book it","rawInput":{"server":"hall","tool":"book","arguments":{"day":7}}}""" },
    };

    [Theory]
    [MemberData(nameof(Wordings))]
    public async Task A_call_of_the_applications_tool_is_one_step_whoever_speaks_of_it_first(string name, string arguments)
    {
        var said = new ToolCall(name, arguments, "x");
        var heard = new ToolResult("x", "as the agent read it", false);

        var agentFirst = new Kept();
        await agentFirst.Recorder.AddAsync(said);
        var call = await agentFirst.Recorder.BeginAsync("book", """{"day":7}""", callId: null);
        await agentFirst.Recorder.EndAsync(call, "booked as 4");
        await agentFirst.Recorder.AddAsync(heard);
        Assert.Equal(["book {\"day\":7} -> booked as 4"], Steps(agentFirst.Context));
        Assert.Equal("x", agentFirst.Context.Live[^1].Reference);

        // the agent's words come down a pipe of their own, and may be read after its call has already been answered
        var late = new Kept();
        await late.Recorder.EndAsync(await late.Recorder.BeginAsync("book", """{"day":7}""", callId: null), "booked as 4");
        await late.Recorder.AddAsync(said);
        await late.Recorder.AddAsync(heard);
        Assert.Equal(["book {\"day\":7} -> booked as 4"], Steps(late.Context));
        Assert.False(late.Recorder.InAStep);
    }

    [Theory] // another tool, other arguments, or a tool of the agent's own whose name only ends alike
    [InlineData("mcp__hall__book", """{"day":8}""")]
    [InlineData("mcp__hall__cancel", """{"day":7}""")]
    [InlineData("notebook", """{"day":7}""")]
    public async Task A_call_that_is_not_plainly_the_same_stays_a_step_of_its_own(string name, string arguments)
    {
        var kept = new Kept();
        await kept.Recorder.AddAsync(new ToolCall(name, arguments, "x"));
        await kept.Recorder.EndAsync(await kept.Recorder.BeginAsync("book", """{"day":7}""", callId: null), "booked");

        Assert.Equal(2, Steps(kept.Context).Length);
        Assert.StartsWith("?" + name, Steps(kept.Context)[0]);
    }

    [Fact]
    public async Task The_same_call_made_twice_is_two_calls_with_a_key_each()
    {
        var kept = new Kept();
        var said = new ToolCall("mcp__hall__book", "{}", "a");
        await kept.Recorder.AddAsync(said);
        await kept.Recorder.AddAsync(said with { CallId = "b" });

        var (one, two) = (await kept.Recorder.BeginAsync("book", "{}", null), await kept.Recorder.BeginAsync("book", "{}", null));
        await kept.Recorder.EndAsync(two, "second");

        Assert.NotEqual(one.Key, two.Key);
        Assert.StartsWith("hall/", one.Key);
        Assert.Equal(["?book {}", "book {} -> second"], Steps(kept.Context));
    }

    [Fact] // an agent's own patience is no evidence of what the application did
    public async Task An_agent_that_stops_waiting_does_not_say_how_the_applications_tool_ended()
    {
        var kept = new Kept();
        await kept.Recorder.AddAsync(new ToolCall("mcp__hall__book", "{}", "a"));
        var call = await kept.Recorder.BeginAsync("book", "{}", null);
        await kept.Recorder.AddAsync(new ToolResult("a", "timed out", true));
        Assert.Equal(["?book {}"], Steps(kept.Context));
        Assert.True(kept.Recorder.InAStep);

        await kept.Recorder.AddAsync(Ended("I gave up."));
        await kept.Recorder.EndAsync(call, "booked as 4");

        Assert.Equal(["book {} -> booked as 4"], Steps(kept.Context));
        Assert.Equal((SessionContextLog.TheApplication, null), (kept.Context.Live[^1].By, kept.Context.Live[^1].Conversation));   // no conversation heard it
        Assert.False(kept.Recorder.InAStep);
    }

    [Fact]
    public async Task A_call_that_was_cancelled_stays_one_nobody_knows_the_end_of_and_holds_nobody_up()
    {
        var kept = new Kept();
        var call = await kept.Recorder.BeginAsync("book", "{}", null);
        var quiet = kept.Recorder.QuietAsync();
        Assert.False(quiet.IsCompleted);

        await kept.Recorder.EndAsync(call, null);
        await quiet.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(["?book {}"], Steps(kept.Context));
        await kept.Recorder.QuietAsync().WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact] // the prompt protocol has no call ids, a model may write a name in its own case, and a guard may have changed the arguments
    public async Task A_loop_in_this_process_needs_no_wording()
    {
        var kept = new Kept();
        await kept.Recorder.AddAsync(new ToolCall("Book", """{"day":7}"""));
        var call = await kept.Recorder.BeginAsync("book", """{"day":8}""", callId: null);
        Assert.Equal("""{"day":8}""", call.ArgumentsJson);
        await kept.Recorder.EndAsync(call, "error: taken");
        await kept.Recorder.AddAsync(new ToolResult(null, "error: taken", true));

        await kept.Recorder.AddAsync(new ToolCall("book", """{"day":7}""", "c9"));
        await kept.Recorder.EndAsync(await kept.Recorder.BeginAsync("book", """{"day":9}""", "c9"), "booked");
        await kept.Recorder.AddAsync(new ToolResult("c9", "booked", false));

        Assert.Equal(["book {\"day\":8} -> failed: taken", "book {\"day\":9} -> booked"], Steps(kept.Context));
    }

    [Fact] // so a host can show what it did itself, whichever agent asked for it and however that one words a call
    public async Task What_the_application_ran_itself_says_which_tool_it_was_and_nothing_else_does()
    {
        var kept = new Kept();
        await kept.Recorder.AddAsync(new ToolCall("mcp__hall__book", "{}", "a"));
        var call = await kept.Recorder.BeginAsync("book", "{}", null);
        Assert.Equal("book", kept.Context.Live[^1].Tool);
        await kept.Recorder.EndAsync(call, "booked");
        await kept.Recorder.AddAsync(new ToolResult("a", "booked", false));
        await kept.Recorder.AddAsync(new ToolCall("Read", "{}", "b"));
        await kept.Recorder.AddAsync(new ToolResult("b", "some file", false));
        await kept.Recorder.AddAsync(new ToolCall("book", "{}", "c"));      // refused before it ran: the application never began it
        await kept.Recorder.AddAsync(new ToolResult("c", "error: tool call refused by approval: no", true));

        Assert.Equal(["book", null, null], kept.Context.Live.Select(e => e.Tool));
    }

    // ── what another agent left to do ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_newcomers_list_loses_nothing_the_last_one_had_left_to_do()
    {
        static PlanUpdated Plan(params (string Text, PlanEntryStatus Status)[] items) => new([.. items.Select(i => new PlanEntry(i.Text, i.Status))]);
        static string Left(SessionContext c) => Assert.Single(c.Live, e => e.Kind == SessionContextKind.Plan).Text;

        var one = await Record(SessionContext.Empty, [new SessionStarted("s-1"),
            Plan(("print", PlanEntryStatus.Completed), ("tell the hall", PlanEntryStatus.Pending), ("buy tea", PlanEntryStatus.InProgress)), Ended("ok")]);

        // another maker's agent: its first list says nothing of what it found, and then finishes one of them
        var two = await Record(one, [new SessionStarted("x-9"), Plan(("look up the deposit", PlanEntryStatus.InProgress))], by: "codex");
        Assert.Equal("[~] look up the deposit\n[ ] tell the hall (left by claude)\n[~] buy tea (left by claude)", Left(two));
        var three = await Record(one, [new SessionStarted("x-9"), Plan(("look up the deposit", PlanEntryStatus.InProgress)),
            Plan(("look up the deposit", PlanEntryStatus.Completed), ("Tell the hall", PlanEntryStatus.Completed))], by: "codex");
        Assert.Equal("[x] look up the deposit\n[x] Tell the hall\n[~] buy tea (left by claude)", Left(three));

        // in a later turn of its own it may drop its own item, and still not another's
        var four = await Record(three, [new SessionStarted("x-9"), Plan(("write to Tom", PlanEntryStatus.Pending))], by: "codex");
        Assert.Equal("[ ] write to Tom\n[~] buy tea (left by claude)", Left(four));
        // and a third agent is told whose each of them was
        var five = await Record(four, [new SessionStarted("g-1"), Plan(("read", PlanEntryStatus.Completed))], by: "grok");
        Assert.Equal("[x] read\n[ ] write to Tom (left by codex)\n[~] buy tea (left by claude)", Left(five));
    }
}
