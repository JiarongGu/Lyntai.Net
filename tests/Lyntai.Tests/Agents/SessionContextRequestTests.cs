using Lyntai.Agents;
using Lyntai.Inference;
using Lyntai.Storage;
using Lyntai.Tests.Fakes;
using Microsoft.Extensions.DependencyInjection;

namespace Lyntai.Tests.Agents;

/// <summary>Requests that arrive while the work runs: kept at once and once, asked one at a time, gone on with after a cut, and answered
/// until the application says it has handed the answer back. Another process is a second application over the same store.</summary>
public class SessionContextRequestTests
{
    private const string Work = "concert";
    private const SessionContextRequestState Waiting = SessionContextRequestState.Waiting, Begun = SessionContextRequestState.Begun,
        Answered = SessionContextRequestState.Answered, Closed = SessionContextRequestState.Closed;

    private static ServiceProvider Host(IServiceProvider? beside = null, Action<LyntaiBuilder>? more = null)
    {
        var services = new ServiceCollection();
        services.AddLyntai(b =>
        {
            b.UseInMemoryStorage();
            more?.Invoke(b);
        });
        if (beside is not null) services.AddSingleton(beside.GetRequiredService<IConversationStore>()).AddSingleton(beside.GetRequiredService<IKeyValueStore>());
        return services.BuildServiceProvider();
    }

    private static SessionContextLog Log(IServiceProvider sp) => sp.GetRequiredService<SessionContextLog>();

    private static AgentProvider Agent(string id, IAgentSession session) => new(new AgentProviderDescriptor
    {
        Id = id,
        Doors = [new AgentDoor { Id = "cli", Kind = AgentDoorKinds.Cli, Abilities = [new AgentAbility(AgentAbilities.Resume, AgentSupport.Supported, AgentAbilitySource.Declared)] }],
    }, _ => session);

    private static SessionEnded Ok(string text, string session = "s-1") => new(ProviderVerdict.Ok, false, null, session, text, null);

    private static async Task<SessionEnded> Ask(SessionContextLog log, IAgentProvider agent, string words = "", string? by = null) =>
        Assert.Single((await log.Open(Work, agent, by: by).StreamAsync(new AgentSessionOptions { Prompt = words }).ToListAsync()).OfType<SessionEnded>());

    private static async Task<string> States(SessionContextLog log) =>
        string.Join(", ", (await log.RequestsAsync(Work)).Select(r => $"{r.Text} {r.State}"));

    /// <summary>An agent that does something while its turn runs, and then ends well.</summary>
    private sealed class DoingSession(Func<Task> meanwhile, string answer) : IAgentSession
    {
        public async IAsyncEnumerable<AgentStreamEvent> StreamAsync(AgentSessionOptions options, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            yield return new SessionStarted("s-1");
            await meanwhile();
            yield return Ok(answer);
        }
    }

    [Fact]
    public async Task What_arrives_while_an_agent_works_is_kept_and_asked_next_one_at_a_time_each_with_its_own_answer()
    {
        await using var here = Host();
        await using var there = Host(here);
        var working = new DoingSession(async () =>
        {
            await Log(there).AddRequestAsync(Work, "Tell the hall.", by: "Tom", reference: "m-2");
            await Log(there).AddRequestAsync(Work, "Order the flowers.", by: "Mei", reference: "m-3");
            // whoever tries is refused, and the request is safe all the same
            Assert.Equal(SessionContextLog.HeldSubtype, (await Ask(Log(there), Agent("codex", new ScriptedAgentSession()))).Subtype);
        }, "Printed.");
        await Ask(Log(here), Agent("claude", working), "Print the letters.", by: "Mei");
        Assert.Equal("Tell the hall. Waiting, Order the flowers. Waiting", await States(Log(here)));

        var next = new ScriptedAgentSession([Ok("The hall knows.")], [Ok("Roses.")]);
        await Ask(Log(here), Agent("claude", next));
        Assert.Equal("Tell the hall.", next.Received[0].Prompt);      // the words themselves, in the same conversation
        Assert.Equal("s-1", next.Received[0].ResumeToken);
        Assert.Equal("Tell the hall. Answered, Order the flowers. Waiting", await States(Log(there)));
        await Ask(Log(here), Agent("claude", next));

        var requests = await Log(there).RequestsAsync(Work);
        Assert.Equal([("Tom", "m-2", "The hall knows."), ("Mei", "m-3", "Roses.")], requests.Select(r => (r.By!, r.Reference!, r.Answer!)));
        var asked = (await Log(here).ReadAsync(Work)).Entries.Single(e => e.Text == "Tell the hall.");
        Assert.Equal(("Tom", "m-2", SessionContextKind.Work), (asked.By, asked.Reference, asked.Kind));
    }

    [Fact] // told of it, an agent may do it before it is asked, and then once more
    public async Task An_agent_at_work_on_something_else_is_not_told_of_a_request_that_waits()
    {
        await using var sp = Host();
        await Log(sp).AppendAsync(Work, new(SessionContextKind.Decided, "Doors open at six."));
        await Log(sp).AddRequestAsync(Work, "Order the flowers.");
        var session = new ScriptedAgentSession([Ok("Six.")]);

        await Ask(Log(sp), Agent("claude", session), "When do doors open?");

        Assert.Contains("Doors open at six.", session.Received[0].Prompt);
        Assert.DoesNotContain("flowers", session.Received[0].Prompt);
        Assert.Equal("Order the flowers. Waiting", await States(Log(sp)));
    }

    [Fact]
    public async Task A_message_that_comes_again_is_the_same_request_however_far_it_has_got()
    {
        await using var here = Host();
        await using var there = Host(here);
        var first = await Log(here).AddRequestAsync(Work, "Send the letters.", "Mei", "m-1");
        Task<SessionContextRequest> Again() => Log(there).AddRequestAsync(Work, "Send the letters.", "Mei", "m-1");

        Assert.Equal(first, await Again());
        await Ask(Log(here), Agent("claude", new ScriptedAgentSession([Ok("Sent.")])));
        Assert.Equal((first.Id, Answered, "Sent."), ((await Again()).Id, (await Again()).State, (await Again()).Answer));
        await Log(here).CloseRequestAsync(Work, first.Id);
        Assert.Equal((first.Id, Closed), ((await Again()).Id, (await Again()).State));

        Assert.Single(await Log(here).RequestsAsync(Work));
        // other words under the same name are no repeat, and are not dropped without a word
        await Assert.ThrowsAsync<ArgumentException>(() => Log(there).AddRequestAsync(Work, "Burn the letters.", "Mei", "m-1"));
        // and with no name nobody can tell two askings apart
        await Log(here).AddRequestAsync(Work, "Ring the bell.");
        await Log(here).AddRequestAsync(Work, "Ring the bell.");
        Assert.Equal(3, (await Log(here).RequestsAsync(Work)).Count);
    }

    [Fact]
    public async Task Of_one_message_taken_in_by_several_at_once_one_request_stands()
    {
        await using var sp = Host();
        var added = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => Log(sp).AddRequestAsync(Work, "Send the letters.", reference: "m-1"))));

        Assert.Single(added.Select(r => r.Id).Distinct());
        Assert.Equal(added[0], Assert.Single(await Log(sp).RequestsAsync(Work)));
    }

    [Fact]
    public async Task One_that_was_cut_off_is_gone_on_with_before_the_next_and_its_done_step_is_told()
    {
        var sent = new List<string>();
        await using var sp = Host(more: b => b.AddTool(_ => new RecoverableFunctionTool("send_letters", (_, _) => Task.FromResult(""),
            (call, _) => Task.FromResult(sent.Contains(call.Key) ? ToolCallFate.Done("sent, receipt 1") : ToolCallFate.NotDone))));
        var log = Log(sp);
        await log.AddRequestAsync(Work, "Send the letters.", "Mei", "m-1");
        await log.AddRequestAsync(Work, "Tell the hall.", "Tom", "m-2");
        await Ask(log, Agent("claude", new ScriptedAgentSession([new SessionStarted("s-1"),
            new SessionEnded(ProviderVerdict.RateLimited, true, null, "s-1", null, null) { Failure = new AgentFailure(AgentFailureKind.Limit, "test") }])));
        // the step the cut left behind, as the log writes one of the application's own
        var step = await sp.GetRequiredService<IConversationStore>().AppendMessageAsync(Work, SessionContextLog.EntryKind, "send_letters {}",
            """{"kind":"Step","author":"Agent","subject":"send_letters","unfinished":true,"tool":"send_letters","arguments":"{}","provider":"claude","door":"cli","session":"s-1"}""");
        sent.Add($"{Work}/e{step.Seq}");
        Assert.Equal("Send the letters. Begun, Tell the hall. Waiting", await States(log));

        var other = new ScriptedAgentSession([Ok("They are out.", "x-1")], [Ok("The hall knows.", "x-1")]);
        await Ask(log, Agent("codex", other));

        Assert.Contains("send_letters {} -> sent, receipt 1", other.Received[0].Prompt);
        Assert.Contains("\nNEW REQUEST FROM THE HOST\n" + SessionContextLog.Finish("Send the letters."), other.Received[0].Prompt);
        Assert.DoesNotContain("Tell the hall.", other.Received[0].Prompt);
        Assert.Equal("Send the letters. Answered, Tell the hall. Waiting", await States(log));
        await Ask(log, Agent("codex", other));
        Assert.Equal("Tell the hall.", other.Received[1].Prompt);
        Assert.Single((await log.ReadAsync(Work)).Entries, e => e.Text == "Send the letters.");
        Assert.Empty((await log.ReadAsync(Work)).LeftOff);
    }

    [Fact] // a question somebody typed in between is neither its answer nor in its way
    public async Task A_question_asked_in_between_does_not_answer_the_one_that_was_cut_off()
    {
        await using var sp = Host();
        var log = Log(sp);
        await log.AddRequestAsync(Work, "Send the letters.");
        var agent = Agent("claude", new ScriptedAgentSession([new SessionStarted("s-1")], [Ok("At six.")], [Ok("They are out.")]));
        await log.Open(Work, agent).StreamAsync(new AgentSessionOptions { Prompt = "" }).ToListAsync();   // the stream just stops

        await Ask(log, agent, "When do doors open?");
        Assert.Equal("Send the letters. Begun", await States(log));
        Assert.Equal("Send the letters.", Assert.Single((await log.ReadAsync(Work)).LeftOff).Text);

        await Ask(log, agent);
        Assert.Equal("They are out.", Assert.Single(await log.RequestsAsync(Work)).Answer);
        Assert.Empty((await log.ReadAsync(Work)).LeftOff);
    }

    [Fact] // the last thing typed was cut off: it is finished before what waits, and once
    public async Task A_question_that_was_cut_off_goes_before_what_waits()
    {
        await using var sp = Host();
        var log = Log(sp);
        var session = new ScriptedAgentSession([new SessionStarted("s-1")], [Ok("Printed.")], [Ok("The hall knows.")]);
        await log.Open(Work, Agent("claude", session)).StreamAsync(new AgentSessionOptions { Prompt = "Print the letters." }).ToListAsync();
        await log.AddRequestAsync(Work, "Tell the hall.");

        await Ask(log, Agent("claude", session));
        Assert.EndsWith(SessionContextLog.GoOn, session.Received[1].Prompt);
        Assert.Equal("Tell the hall. Waiting", await States(log));
        await Ask(log, Agent("claude", session));
        Assert.Equal("Tell the hall.", session.Received[2].Prompt);
    }

    [Fact] // two that both saw something waiting: the one that comes second must not have an agent do it all again
    public async Task With_nothing_left_no_agent_is_asked()
    {
        await using var sp = Host();
        var log = Log(sp);
        await log.AddRequestAsync(Work, "Send the letters.");
        var session = new ScriptedAgentSession([Ok("Sent.")]);
        await Ask(log, Agent("claude", session));

        var second = await Ask(log, Agent("claude", session));

        Assert.Equal((SessionContextLog.NothingLeftSubtype, true, AgentDelivery.NeverSent), (second.Subtype, second.IsError, second.Failure!.Delivery));
        Assert.Single(session.Received);
        Assert.Null(await log.HolderAsync(Work));
    }

    [Fact] // whoever posted it was refused, and the turn that refused them was only about to leave
    public async Task One_posted_while_a_turn_finds_nothing_left_is_asked_by_that_turn()
    {
        await using var there = Host();
        await Log(there).AddRequestAsync(Work, "Send the letters.");
        await Ask(Log(there), Agent("claude", new ScriptedAgentSession([Ok("Sent.")])));
        var posted = false;
        var store = new HookedConversationStore(there.GetRequiredService<IConversationStore>(), async (kind, payload) =>
        {
            if (posted || kind != SessionContextLog.TurnKind || payload != "over") return;
            posted = true;
            await Log(there).AddRequestAsync(Work, "Tell the hall.");
            Assert.Equal(SessionContextLog.HeldSubtype, (await Ask(Log(there), Agent("codex", new ScriptedAgentSession()))).Subtype);
        });
        await using var here = Host(more: b => b.Services.AddSingleton<IConversationStore>(store));

        var end = await Ask(Log(here), Agent("claude", new ScriptedAgentSession([Ok("The hall knows.")])));

        Assert.True(posted);
        Assert.Equal((null, "The hall knows."), (end.Subtype, end.FinalText));
        Assert.Equal("Send the letters. Answered, Tell the hall. Answered", await States(Log(there)));
    }

    [Fact]
    public async Task That_nothing_is_left_is_said_once_the_work_is_free()
    {
        await using var sp = Host();
        await Log(sp).AddRequestAsync(Work, "Send the letters.");
        var agent = Agent("claude", new ScriptedAgentSession([Ok("Sent.")]));
        await Ask(Log(sp), agent);

        await foreach (var e in Log(sp).Open(Work, agent).StreamAsync(new AgentSessionOptions { Prompt = "" }))
        {
            Assert.Equal(SessionContextLog.NothingLeftSubtype, Assert.IsType<SessionEnded>(e).Subtype);
            Assert.Null(await Log(sp).HolderAsync(Work));
        }
    }

    [Fact]
    public async Task An_answer_is_found_after_a_restart_until_it_was_handed_back()
    {
        await using var before = Host();
        var added = await Log(before).AddRequestAsync(Work, "Send the letters.", "Mei", "m-1");
        await Ask(Log(before), Agent("claude", new ScriptedAgentSession([Ok("Sent.")])));

        await using var after = Host(before);                          // it died before Mei was told
        var left = Assert.Single(await Log(after).LeftOffAsync().ToListAsync());
        Assert.Empty(left.Context.LeftOff);
        Assert.Equal((added.Id, "Mei", "Sent."), (left.Requests.Single().Id, left.Requests.Single().By, left.Requests.Single().Answer));

        var closed = await Log(after).CloseRequestAsync(Work, added.Id);
        Assert.Equal((Closed, "Sent."), (closed.State, closed.Answer));
        await Log(after).CloseRequestAsync(Work, added.Id);            // twice is once
        Assert.Empty(await Log(after).LeftOffAsync().ToListAsync());
        await Assert.ThrowsAsync<KeyNotFoundException>(() => Log(after).CloseRequestAsync(Work, "r99"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task One_that_is_no_longer_wanted_is_never_asked_again(bool begun)
    {
        await using var sp = Host();
        var log = Log(sp);
        var unwanted = await log.AddRequestAsync(Work, "Order the flowers.", "Mei");
        if (begun) await log.Open(Work, Agent("claude", new ScriptedAgentSession([new SessionStarted("s-1")]))).StreamAsync(new AgentSessionOptions { Prompt = "" }).ToListAsync();
        Assert.Equal(begun ? Begun : Waiting, Assert.Single(await log.RequestsAsync(Work)).State);

        await log.CloseRequestAsync(Work, unwanted.Id, by: "Tom");
        await log.AddRequestAsync(Work, "Tell the hall.");
        var next = new ScriptedAgentSession([Ok("The hall knows.", "x-1")]);
        await Ask(log, Agent("codex", next));

        Assert.EndsWith("Tell the hall.", next.Received[0].Prompt);
        if (begun) Assert.Contains("(no longer wanted) Order the flowers.", next.Received[0].Prompt);   // it may have been half done
        else Assert.DoesNotContain("flowers", next.Received[0].Prompt);
        Assert.Equal("Order the flowers. Closed, Tell the hall. Answered", await States(log));
        Assert.Empty((await log.ReadAsync(Work)).LeftOff);
    }

    [Fact] // the documented way to close what was left off, by a word of a person's
    public async Task One_whose_words_were_replaced_in_the_record_is_closed_too()
    {
        await using var sp = Host();
        var log = Log(sp);
        await log.AddRequestAsync(Work, "Order the flowers.");
        await log.Open(Work, Agent("claude", new ScriptedAgentSession([new SessionStarted("s-1")]))).StreamAsync(new AgentSessionOptions { Prompt = "" }).ToListAsync();

        await log.AppendAsync(Work, new(SessionContextKind.Work, "never mind") { Supersedes = Assert.Single((await log.ReadAsync(Work)).LeftOff).Id });

        Assert.Equal("Order the flowers. Closed", await States(log));
        Assert.Empty(await log.LeftOffAsync().ToListAsync());
    }
}
