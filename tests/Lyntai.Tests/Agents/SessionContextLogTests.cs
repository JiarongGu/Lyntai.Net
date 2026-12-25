using Lyntai.Agents;
using Lyntai.Inference;
using Lyntai.Storage;
using Lyntai.Tests.Fakes;
using Microsoft.Extensions.DependencyInjection;

namespace Lyntai.Tests.Agents;

/// <summary>One record of a piece of work, and any agent going on from it: what crosses when another maker's agent takes over, what the
/// same agent is told on its own conversation, and what is left when a turn is cut off. Scripted sessions over a real store.</summary>
public class SessionContextLogTests
{
    private const string Work = "concert";

    private static readonly string LogFolder = TestPaths.DevtoolsDir("_test-scratch");

    private sealed record World(ServiceProvider Services, SessionContextLog Log) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Services.DisposeAsync();
    }

    private static World Open(Action<LyntaiBuilder>? more = null)
    {
        var services = new ServiceCollection();
        services.AddLyntai(b =>
        {
            b.UseInMemoryStorage();
            more?.Invoke(b);
        });
        var sp = services.BuildServiceProvider();
        return new World(sp, sp.GetRequiredService<SessionContextLog>());
    }

    private static AgentProvider Agent(string id, IAgentSession session, AgentSupport resume = AgentSupport.Supported) => new(
        new AgentProviderDescriptor
        {
            Id = id,
            Doors = [new AgentDoor { Id = "cli", Kind = AgentDoorKinds.Cli, Abilities = [new AgentAbility(AgentAbilities.Resume, resume, AgentAbilitySource.Declared)] }],
        }, _ => session);

    private static SessionEnded Ok(string session, string text) => new(ProviderVerdict.Ok, false, null, session, text, null);

    private static async Task<List<AgentStreamEvent>> Ask(SessionContextLog log, IAgentProvider agent, string words, string? folder = null) =>
        await log.Open(Work, agent, folder: folder).StreamAsync(new AgentSessionOptions { Prompt = words }).ToListAsync();

    /// <summary>An old session of one maker's agent: told two things, a list of what is left, one tool that answered and one cut off.</summary>
    private static ScriptedAgentSession OldSession() => new(
        [
            new SessionStarted("s-1"),
            new PlanUpdated([new PlanEntry("print the letters", PlanEntryStatus.Completed), new PlanEntry("book the hall", PlanEntryStatus.Pending)]),
            new ToolCall("Print", "{\"copies\":60}", "c1"), new ToolResult("c1", "printed, job 17", false),
            new TextDelta("Printed."), Ok("s-1", "Printed 60 letters."),
        ],
        [new SessionStarted("s-1"), new ToolCall("Send", "{\"to\":\"all\"}", "c2")],   // and the stream stops: nobody knows
        [new SessionStarted("s-1"), Ok("s-1", "Mei has it.")]);

    [Fact]
    public async Task Another_makers_agent_is_told_what_holds_what_was_done_what_nobody_knows_and_what_is_left()
    {
        await using var w = Open();
        var old = Agent("claude", OldSession());
        await Ask(w.Log, old, "Print the letters for 60 people.");
        await Ask(w.Log, old, "Send them.");
        await Ask(w.Log, old, "Who has the key?");                     // said nothing of the list
        var rule = await w.Log.AppendAsync(Work, new(SessionContextKind.Decided, "Doors open at six.") { By = "Mei", Reference = "letter of 3 March" });
        await w.Log.AppendAsync(Work, new(SessionContextKind.Decided, "Doors open at seven.") { By = "Mei", Supersedes = rule.Id });

        var newcomer = new ScriptedAgentSession([new SessionStarted("x-9"), Ok("x-9", "On it.")]);
        await Ask(w.Log, Agent("codex", newcomer), "Go on.");

        var sent = newcomer.Received.Single();
        Assert.Null(sent.ResumeToken);
        Assert.EndsWith("\nNEW REQUEST FROM THE HOST\nGo on.", sent.Prompt);
        var head = sent.Prompt[..^"\nNEW REQUEST FROM THE HOST\nGo on.".Length];
        Assert.DoesNotContain("Go on.", head);                         // the request is told once
        foreach (var words in new[] { "Print the letters for 60 people.", "Send them.", "Who has the key?" }) Assert.Contains(words, head);
        Assert.Contains("(Mei, ", head);
        Assert.Contains($"in place of {rule.Id}) Doors open at seven.", head);
        Assert.DoesNotContain("at six", head);                         // what was corrected is not told as holding
        Assert.Contains("[ ] book the hall", head);
        Assert.Contains("Print {\"copies\":60} -> printed, job 17", head);
        var unknown = head[head.IndexOf("BEGUN AND NEVER ANSWERED", StringComparison.Ordinal)..].Split('\n')[1];
        Assert.StartsWith("> [", unknown);
        Assert.Contains("(claude, ", unknown);
        Assert.Contains("call c2) Send {\"to\":\"all\"}", unknown);
        Assert.Contains("> [", head.Split('\n').Single(l => l.EndsWith("Printed 60 letters.")));
    }

    [Fact]
    public async Task The_original_of_a_correction_and_every_answer_in_full_are_in_the_files_a_newcomer_is_pointed_to()
    {
        await using var w = Open(b => b.ConfigureSessionContext(o => o.PromptBudget = 900));
        var folder = Path.Combine(LogFolder, $"handed-{Guid.NewGuid():N}");
        try
        {
            var first = await w.Log.AppendAsync(Work, new(SessionContextKind.Decided, "Doors open at six.") { By = "Mei", Reference = "letter of 3 March" });
            await w.Log.AppendAsync(Work, new(SessionContextKind.Decided, "Doors open at seven.") { Supersedes = first.Id });
            await Ask(w.Log, Agent("claude", new ScriptedAgentSession([new SessionStarted("s"),
                new ToolCall("Read", "{\"file\":\"rules\"}", "c1"), new ToolResult("c1", "Rules.\n" + new string('x', 600) + "\nThe deposit is 80.", false), Ok("s", "Read.")])), "Read the rules.");
            var newcomer = new ScriptedAgentSession([Ok("x", "ok")]);
            await Ask(w.Log, Agent("codex", newcomer), "Go on.", folder);

            Assert.Contains($"FILES in {folder} ", newcomer.Received[0].Prompt);
            Assert.DoesNotContain("deposit", newcomer.Received[0].Prompt);
            Assert.Contains("The deposit is 80.", File.ReadAllText(Path.Combine(folder, "steps.md")));
            var history = File.ReadAllText(Path.Combine(folder, "history.md"));
            Assert.Contains("from letter of 3 March", history);
            Assert.Contains("Doors open at six.", history);
            Assert.DoesNotContain("Read {", history);                  // a call's own answer is no change of mind
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task With_no_folder_no_words_point_to_a_file()
    {
        await using var w = Open();
        await Ask(w.Log, Agent("claude", OldSession()), "Print the letters.");
        var newcomer = new ScriptedAgentSession([Ok("x", "ok")]);
        await Ask(w.Log, Agent("codex", newcomer), "Go on.");

        Assert.DoesNotContain(".md", newcomer.Received[0].Prompt);
        Assert.DoesNotContain("FILES", newcomer.Received[0].Prompt);
    }

    [Fact]
    public async Task The_same_agent_goes_on_in_its_own_conversation_and_hears_only_what_is_new_with_the_words_it_replaces()
    {
        await using var w = Open();
        var session = new ScriptedAgentSession([new SessionStarted("s-1"), Ok("s-1", "Noted.")], [Ok("s-1", "Yes.")], [Ok("s-1", "Yes.")]);
        var agent = Agent("claude", session);
        await Ask(w.Log, agent, "The letters go to 60 people.");
        Assert.Equal("The letters go to 60 people.", session.Received[0].Prompt);   // nothing to tell yet, so nothing is added
        var said = (await w.Log.ReadAsync(Work)).Entries[0];
        await w.Log.AppendAsync(Work, new(SessionContextKind.Work, "The letters go to 90.") { By = "Mei", Supersedes = said.Id });

        await Ask(w.Log, agent, "Go on.");
        await Ask(w.Log, agent, "And on.");

        Assert.Equal("s-1", session.Received[1].ResumeToken);
        Assert.Contains("replaces \"The letters go to 60 people.\": The letters go to 90.", session.Received[1].Prompt);
        Assert.DoesNotContain("Noted.", session.Received[1].Prompt);   // its own words are not said back to it
        Assert.Equal("And on.", session.Received[2].Prompt);           // told once
    }

    [Fact]
    public async Task A_correction_written_while_a_turn_runs_reaches_the_next_one()
    {
        await using var w = Open();
        var session = new ScriptedAgentSession([new SessionStarted("s-1"), new TextDelta("thinking"), Ok("s-1", "Done.")], [Ok("s-1", "Yes.")]);
        await foreach (var e in w.Log.Open(Work, Agent("claude", session)).StreamAsync(new AgentSessionOptions { Prompt = "Start." }))
            if (e is TextDelta) await w.Log.AppendAsync(Work, new(SessionContextKind.Decided, "Not on Sunday."));

        await Ask(w.Log, Agent("claude", session), "Go on.");

        Assert.Contains("decided: Not on Sunday.", session.Received[1].Prompt);
    }

    [Fact]
    public async Task A_step_nobody_knows_the_end_of_is_told_until_somebody_says_what_became_of_it()
    {
        await using var w = Open();
        var session = new ScriptedAgentSession([new SessionStarted("s-1"), new ToolCall("Send", "{}", "c2")], [Ok("s-1", "I see.")], [Ok("s-1", "Good.")]);
        var agent = Agent("claude", session);
        await Ask(w.Log, agent, "Send them.");
        await Ask(w.Log, agent, "What now?");
        Assert.Contains("BEGUN AND NEVER ANSWERED", session.Received[1].Prompt);

        var step = (await w.Log.ReadAsync(Work)).Live.Single(e => e.Unfinished && e.Kind == SessionContextKind.Step);
        await w.Log.AppendAsync(Work, new(SessionContextKind.Step, "They did go out, I saw them.") { By = "Tom", Supersedes = step.Id });
        await Ask(w.Log, agent, "And now?");

        Assert.DoesNotContain("NEVER ANSWERED", session.Received[2].Prompt);
        Assert.Contains("(Tom, ", session.Received[2].Prompt);
        Assert.Contains("on Send {}) step: They did go out, I saw them.", session.Received[2].Prompt);
    }

    [Fact]
    public async Task A_request_that_left_no_trace_of_the_agent_is_told_again_and_not_sent_again()
    {
        await using var w = Open();
        var session = new ScriptedAgentSession([new SessionStarted("s-1"), Ok("s-1", "Hello.")], [Ok("s-1", "Yes.")]);
        var agent = Agent("claude", session);
        await Ask(w.Log, agent, "Hello.");
        // the process died right after the words were kept: what the log then holds, written as Open writes it
        await w.Log.AppendAsync(Work, new(SessionContextKind.Work, "Book the hall.") { Conversation = new("claude", "cli") });

        await Ask(w.Log, agent, "Are you there?");

        Assert.EndsWith("\nAre you there?", session.Received[1].Prompt);
        Assert.Contains("asked of claude, and no finished answer is recorded) work: Book the hall.", session.Received[1].Prompt);
    }

    [Fact]
    public async Task A_conversation_the_agent_no_longer_has_starts_again_in_the_same_turn_with_one_end()
    {
        await using var w = Open();
        SessionEnded Gone(AgentConflict conflict = AgentConflict.None) => new(ProviderVerdict.Failed, true, null, null, null, "No conversation found")
        {
            Failure = new AgentFailure(AgentFailureKind.Fatal, "test") { Delivery = AgentDelivery.NeverSent, Conflict = conflict },
        };
        var session = new ScriptedAgentSession([new SessionStarted("s-1"), Ok("s-1", "Hello.")], [Gone()], [new SessionStarted("s-2"), Ok("s-2", "Hello again.")], [Gone(AgentConflict.ConversationHeld)]);
        var agent = Agent("claude", session);
        await Ask(w.Log, agent, "Hello.");

        var events = await Ask(w.Log, agent, "Still there?");

        Assert.Equal("Hello again.", Assert.Single(events.OfType<SessionEnded>()).FinalText);
        Assert.Equal(["s-1", null], session.Received.Skip(1).Take(2).Select(o => o.ResumeToken));
        Assert.Contains("Hello.", session.Received[2].Prompt);
        Assert.Equal("s-2", AgentHandover.Decide(await w.Log.ReadAsync(Work), agent.Describe(), "cli").ResumeToken);

        // one another process holds is the host's to decide: no new conversation behind its back
        Assert.True(Assert.Single((await Ask(w.Log, agent, "And now?")).OfType<SessionEnded>()).IsError);
        Assert.Equal(4, session.Received.Count);
    }

    [Fact]
    public async Task A_turn_stopped_half_way_is_kept_as_stopped_with_what_was_said()
    {
        await using var w = Open();
        using var stop = new CancellationTokenSource();
        var session = new ScriptedAgentSession([new SessionStarted("s-1"), new TextDelta("Half an ans"), Ok("s-1", "never seen")]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var e in w.Log.Open(Work, Agent("claude", session)).StreamAsync(new AgentSessionOptions { Prompt = "Tell me." }, stop.Token))
                if (e is TextDelta) await stop.CancelAsync();
        });

        var last = (await w.Log.ReadAsync(Work)).Entries[^1];
        Assert.Equal((SessionContextKind.Standing, true, "s-1"), (last.Kind, last.Unfinished, last.Conversation!.SessionId));
        Assert.Equal("Half an ans\n(the turn was stopped before it ended)", last.Text);
    }

    [Fact]
    public async Task Every_request_that_got_no_finished_answer_stays_marked_whoever_answered_the_next()
    {
        await using var w = Open();
        var agent = Agent("claude", new ScriptedAgentSession([new SessionStarted("s-1"), new TextDelta("half")], [Ok("s-1", "Six.")]));
        await Ask(w.Log, agent, "Send the letters.");
        await Ask(w.Log, agent, "When do doors open?");
        var newcomer = new ScriptedAgentSession([Ok("x", "ok")]);
        await Ask(w.Log, Agent("codex", newcomer), "Go on.");

        var told = newcomer.Received[0].Prompt.Split('\n');
        Assert.Contains("asked of claude, and no finished answer is recorded", told.Single(l => l.EndsWith("Send the letters.")));
        Assert.DoesNotContain("no finished answer", told.Single(l => l.EndsWith("When do doors open?")));
    }

    [Fact]
    public async Task Who_is_asking_is_kept_with_the_request_and_the_day_is_the_one_where_the_host_is()
    {
        await using var w = Open();
        await w.Log.Open(Work, Agent("claude", new ScriptedAgentSession([Ok("s", "ok")])), by: "Mei").StreamAsync(new AgentSessionOptions { Prompt = "Send them." }).ToListAsync();

        var asked = (await w.Log.ReadAsync(Work)).Entries[0];

        Assert.Equal(("Mei", DateTimeOffset.Now.Offset), (asked.By, asked.At!.Value.Offset));
    }

    [Fact]
    public async Task A_resume_token_of_the_hosts_own_is_refused()
    {
        await using var w = Open();
        await Assert.ThrowsAsync<ArgumentException>(async () => await w.Log.Open(Work, Agent("claude", new ScriptedAgentSession()))
            .StreamAsync(new AgentSessionOptions { Prompt = "x", ResumeToken = "mine" }).ToListAsync());
        Assert.Equal(0, (await w.Log.ReadAsync(Work)).Count);
    }

    // ── the record itself ───────────────────────────────────────────────────────────────────────────

    public static TheoryData<string> Backends => ["memory", "files", "sqlite"];

    [Theory]
    [MemberData(nameof(Backends))]
    public async Task Every_field_comes_back_from_the_store_and_the_hosts_own_events_in_the_thread_are_left_alone(string backend)
    {
        var path = Path.Combine(LogFolder, $"context-{Guid.NewGuid():N}");
        ServiceProvider Host()
        {
            var services = new ServiceCollection();
            services.AddLyntai(b => _ = backend switch
            {
                "files" => b.UseFileSystemStorage(o => o.Root = path),
                "sqlite" => b.UseSqliteStorage(path + ".db"),
                _ => b.UseInMemoryStorage(),
            });
            return services.BuildServiceProvider();
        }

        var at = new DateTimeOffset(2026, 3, 3, 9, 30, 0, TimeSpan.FromHours(8));
        var host = Host();
        try
        {
            var log = host.GetRequiredService<SessionContextLog>();
            var store = host.GetRequiredService<IConversationStore>();
            var first = await log.AppendAsync(Work, new(SessionContextKind.Found, "钥匙在老李那里。\nsecond line")
            {
                Subject = "keys", By = "Mei", At = at, Reference = "notes/memory::3",
            });
            await store.AppendMessageAsync(Work, "answer", "the host's own event");
            var step = await log.AppendAsync(Work, new(SessionContextKind.Step, "Send {}")
            {
                Conversation = new AgentConversationSource("claude", "cli", "work") { SessionId = "s-1" }, Unfinished = true, Subject = "Send",
            }, SessionContextAuthor.Agent);

            if (backend != "memory") { await host.DisposeAsync(); host = Host(); log = host.GetRequiredService<SessionContextLog>(); }
            var read = await log.ReadAsync(Work);

            Assert.Equal([first, step], read.Entries);
            Assert.Equal((at, "e1", "e3"), (read.Entries[0].At, first.Id, step.Id));
            Assert.NotNull(step.At);                                   // nothing stated: when it was stored
        }
        finally
        {
            await host.DisposeAsync();
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            if (backend == "sqlite")
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                foreach (var file in Directory.GetFiles(LogFolder, Path.GetFileName(path) + "*")) File.Delete(file);
            }
        }
    }

    [Fact]
    public async Task An_append_that_breaks_a_rule_is_refused_and_nothing_is_kept()
    {
        await using var w = Open();
        await w.Log.AppendAsync(Work, new(SessionContextKind.Decided, "a"));

        await Assert.ThrowsAsync<ArgumentException>(() => w.Log.AppendAsync(Work, new(SessionContextKind.Decided, "b") { Id = "mine" }));
        await Assert.ThrowsAsync<ArgumentException>(() => w.Log.AppendAsync(Work, new(SessionContextKind.Decided, "b") { Supersedes = "e9" }));
        await Assert.ThrowsAsync<ArgumentException>(() => w.Log.AppendAsync(Work, new(SessionContextKind.Work, "b"), SessionContextAuthor.Agent));
        await Assert.ThrowsAsync<ArgumentException>(() => w.Log.AppendAsync(Work, new(SessionContextKind.Decided, " ")));

        Assert.Equal(1, (await w.Log.ReadAsync(Work)).Count);
    }

    [Fact]
    public async Task Two_processes_that_replace_one_entry_at_once_leave_both_replacements_standing()
    {
        await using var w = Open();
        var store = w.Services.GetRequiredService<IConversationStore>();
        var old = await w.Log.AppendAsync(Work, new(SessionContextKind.Decided, "six"));
        await w.Log.AppendAsync(Work, new(SessionContextKind.Decided, "seven") { Supersedes = old.Id });
        // the other process had read the context before that landed
        await store.AppendMessageAsync(Work, SessionContextLog.EntryKind, "eight", $$"""{"kind":"Decided","author":"Host","supersedes":"{{old.Id}}"}""");

        Assert.Equal(["seven", "eight"], (await w.Log.ReadAsync(Work)).Live.Select(e => e.Text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("""{"kind":"Mood","author":"Host"}""")]
    public async Task An_entry_that_cannot_be_read_is_named_and_never_skipped(string? metadata)
    {
        await using var w = Open();
        await w.Log.AppendAsync(Work, new(SessionContextKind.Decided, "a"));
        await w.Services.GetRequiredService<IConversationStore>().AppendMessageAsync(Work, SessionContextLog.EntryKind, "b", metadata);

        var thrown = await Assert.ThrowsAsync<FormatException>(() => w.Log.ReadAsync(Work));

        Assert.Contains("Entry 2", thrown.Message);
        Assert.Contains(Work, thrown.Message);
    }

    [Fact]
    public async Task A_step_keeps_no_more_of_a_tool_than_the_host_allows()
    {
        async Task<string> Kept(int characters)
        {
            await using var w = Open(b => b.ConfigureSessionContext(o => o.StepCharacters = characters));
            await Ask(w.Log, Agent("claude", new ScriptedAgentSession([new ToolCall("Read", "{\"file\":\"secrets\"}", "c1"), new ToolResult("c1", "hunter2 🙂🙂🙂", false), Ok("s", "ok")])), "Go.");
            return (await w.Log.ReadAsync(Work)).Live.Single(e => e.Kind == SessionContextKind.Step).Text;
        }

        Assert.Equal("Read -> answered", await Kept(0));
        Assert.Equal("Read {\"file\":\"… (18 characters in all) -> hunter2 🙂… (11 characters in all)", await Kept(9));
        Assert.Throws<ArgumentOutOfRangeException>(() => Open(b => b.ConfigureSessionContext(o => o.StepCharacters = -1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Open(b => b.ConfigureSessionContext(o => o.PromptBudget = 0)));
    }
}
