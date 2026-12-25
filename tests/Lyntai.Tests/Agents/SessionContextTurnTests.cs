using System.Diagnostics;
using System.Threading.Channels;
using Lyntai.Agents;
using Lyntai.Inference;
using Lyntai.Storage;
using Lyntai.Tests.Fakes;
using Lyntai.Tools.Mcp;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;

namespace Lyntai.Tests.Agents;

/// <summary>Who is at work on a context, and how the work changes hands while it runs or after it was cut off: one turn at a time in
/// whichever process, a turn asked to let go, a step the application finds the end of, going on with no new words, and finding what
/// was left off. The other process is a record another process would have left, on a real process id.</summary>
public class SessionContextTurnTests
{
    private const string Work = "concert";
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(20);

    private static ServiceProvider Host(Action<LyntaiBuilder>? more = null, IConversationStore? store = null, IKeyValueStore? keys = null)
    {
        var services = new ServiceCollection();
        services.AddLyntai(b =>
        {
            b.UseInMemoryStorage();
            more?.Invoke(b);
        });
        // a second application over the same stores: what another process, or another screen, would be
        if (store is not null) services.AddSingleton(store);
        if (keys is not null) services.AddSingleton(keys);
        return services.BuildServiceProvider();
    }

    private static SessionContextLog Log(IServiceProvider sp) => sp.GetRequiredService<SessionContextLog>();

    private static AgentProvider Agent(string id, IAgentSession session, params AgentAbility[] abilities) => new(
        new AgentProviderDescriptor
        {
            Id = id,
            Doors = [new AgentDoor { Id = "cli", Kind = AgentDoorKinds.Cli, Abilities = [new AgentAbility(AgentAbilities.Resume, AgentSupport.Supported, AgentAbilitySource.Declared), .. abilities] }],
        }, _ => session);

    private static SessionEnded Ok(string session, string text) => new(ProviderVerdict.Ok, false, null, session, text, null);

    private static Task<List<AgentStreamEvent>> Ask(SessionContextLog log, IAgentProvider agent, string words, string? by = null, bool takeOver = false) =>
        log.Open(Work, agent, by: by, takeOver: takeOver).StreamAsync(new AgentSessionOptions { Prompt = words }).ToListAsync().AsTask();

    private static SessionEnded End(IEnumerable<AgentStreamEvent> events) => Assert.Single(events.OfType<SessionEnded>());

    /// <summary>An agent whose turn the test writes as it goes.</summary>
    private sealed class LiveSession : IAgentSession
    {
        private readonly Channel<AgentStreamEvent> _events = Channel.CreateUnbounded<AgentStreamEvent>();
        public AgentSessionOptions? Received { get; private set; }

        public void Say(params AgentStreamEvent[] events)
        {
            foreach (var e in events) _events.Writer.TryWrite(e);
        }

        public async IAsyncEnumerable<AgentStreamEvent> StreamAsync(AgentSessionOptions options, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            Received = options;
            await foreach (var e in _events.Reader.ReadAllAsync(ct))
            {
                yield return e;
                if (e is SessionEnded) yield break;
            }
        }
    }

    private static async Task Until(Func<Task<bool>> held)
    {
        for (var clock = Stopwatch.StartNew(); !await held();)
        {
            Assert.True(clock.Elapsed < Soon, "it never came to hold");
            await Task.Delay(20);
        }
    }

    private static Task Running(SessionContextLog log, SessionContextKind kind, string words) =>
        Until(async () => (await log.ReadAsync(Work)).Entries.Any(e => e.Kind == kind && e.Text.Contains(words)));

    // ── one at a time ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task While_one_is_at_work_another_is_refused_told_who_and_keeps_nothing()
    {
        await using var here = Host();
        await using var there = Host(store: here.GetRequiredService<IConversationStore>(), keys: here.GetRequiredService<IKeyValueStore>());
        var live = new LiveSession();
        var going = Ask(Log(here), Agent("claude", live), "Send the letters.", by: "Mei");
        live.Say(new SessionStarted("s-1"), new ToolCall("Bash", "{}", "c1"));
        await Running(Log(here), SessionContextKind.Step, "Bash");
        var before = (await Log(there).ReadAsync(Work)).Count;

        var newcomer = new ScriptedAgentSession([Ok("x", "never asked")]);
        var refused = End(await Ask(Log(there), Agent("codex", newcomer), "Go on.", by: "Tom"));

        Assert.Equal((SessionContextLog.HeldSubtype, true, AgentDelivery.NeverSent), (refused.Subtype, refused.IsError, refused.Failure!.Delivery));
        Assert.Contains("claude is at work on it for Mei since", refused.Diagnostic);
        Assert.Contains($"in process {Environment.ProcessId} on {Environment.MachineName}.", refused.Diagnostic);
        Assert.Empty(newcomer.Received);
        Assert.Equal(before, (await Log(there).ReadAsync(Work)).Count);
        var holder = await Log(there).HolderAsync(Work);
        Assert.Equal(("claude", "Mei", SessionContextTurnState.Running), (holder!.Agent.ProviderId, holder.By, holder.State));
        // one that is known to run is not taken from either
        Assert.Equal(SessionContextLog.HeldSubtype, End(await Ask(Log(there), Agent("codex", newcomer), "Go on.", takeOver: true)).Subtype);

        live.Say(new ToolResult("c1", "sent", false), Ok("s-1", "Done."));
        Assert.Equal("Done.", End(await going.WaitAsync(Soon)).FinalText);
        Assert.Null(await Log(there).HolderAsync(Work));
        Assert.Equal("never asked", End(await Ask(Log(there), Agent("codex", newcomer), "Go on.")).FinalText);
    }

    [Fact] // every one of them has read that nobody is at work before any of them says that it is
    public async Task Of_several_that_begin_at_once_one_goes_on_and_the_others_sent_nothing()
    {
        const int several = 4;
        await using var plain = Host();
        var (all, come) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), 0);
        await using var sp = Host(store: new HookedConversationStore(plain.GetRequiredService<IConversationStore>(), async (kind, payload) =>
        {
            if (kind != SessionContextLog.TurnKind || payload != "begun") return;
            if (Interlocked.Increment(ref come) == several) all.SetResult();
            await all.Task.WaitAsync(Soon);
        }));
        var log = Log(sp);
        var sessions = Enumerable.Range(0, several).Select(_ => new LiveSession()).ToList();

        var asked = sessions.Select((s, i) => Ask(log, Agent($"agent-{i}", s), $"I am {i}.")).ToList();
        await Until(() => Task.FromResult(asked.Count(t => t.IsCompleted) == several - 1 && sessions.Any(s => s.Received is not null)));

        var winner = Assert.Single(sessions, s => s.Received is not null);
        Assert.All(asked.Where(t => t.IsCompleted), t => Assert.Equal(SessionContextLog.HeldSubtype, End(t.Result).Subtype));
        winner.Say(Ok("s", "Mine."));
        await Task.WhenAll(asked).WaitAsync(Soon);
        Assert.Single((await log.ReadAsync(Work)).Entries, e => e.Kind == SessionContextKind.Work);   // the others' words are still theirs to say
        Assert.Null(await log.HolderAsync(Work));
    }

    [Fact]
    public async Task A_turn_its_reader_walked_away_from_or_that_was_stopped_holds_nothing()
    {
        await using var sp = Host();
        var log = Log(sp);
        var agent = Agent("claude", new ScriptedAgentSession([new SessionStarted("s"), new TextDelta("a"), Ok("s", "x")], [new SessionStarted("s"), new TextDelta("b"), Ok("s", "x")]));
        await foreach (var e in log.Open(Work, agent).StreamAsync(new AgentSessionOptions { Prompt = "One." })) if (e is TextDelta) break;
        Assert.Null(await log.HolderAsync(Work));

        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var e in log.Open(Work, agent).StreamAsync(new AgentSessionOptions { Prompt = "Two." }, stop.Token)) if (e is TextDelta) await stop.CancelAsync();
        });
        Assert.Null(await log.HolderAsync(Work));
    }

    /// <summary>What <see cref="SessionContextLog"/> of another process leaves behind when that process ends in the middle of a turn.</summary>
    private static async Task LeaveBehind(IConversationStore store, int process, string? started, string? machine = null, string? space = null, bool asked = true)
    {
        if (await store.GetThreadAsync(Work) is null) await store.CreateThreadAsync(Work);
        var from = $$""""machine":"{{machine ?? TurnProcess.Current.Machine}}","space":"{{space ?? TurnProcess.Current.Space}}","process":{{process}}{{(started is null ? "" : $",\"started\":\"{started}\"")}}"""";
        await store.AppendMessageAsync(Work, SessionContextLog.TurnKind, "begun", $$"""{"turn":"t{{process}}","provider":"claude","door":"cli","by":"Mei","{{from}}}""");
        if (!asked) return;
        await store.AppendMessageAsync(Work, SessionContextLog.EntryKind, "Send the letters.", """{"kind":"Work","author":"Host","by":"Mei","provider":"claude","door":"cli"}""");
        await store.AppendMessageAsync(Work, SessionContextLog.EntryKind, "Bash {}",
            """{"kind":"Step","author":"Agent","subject":"Bash","reference":"c1","unfinished":true,"provider":"claude","door":"cli","session":"s-1"}""");
    }

    private static Process Another() => Process.Start(new ProcessStartInfo("node", ["-e", "setTimeout(()=>{}, 60000)"]) { UseShellExecute = false, CreateNoWindow = true })!;

    [Fact] // a real process: alive it holds the work, and from the moment it is gone it does not
    public async Task A_turn_of_another_process_holds_the_work_as_long_as_that_process_lives()
    {
        await using var sp = Host();
        var (log, store) = (Log(sp), sp.GetRequiredService<IConversationStore>());
        using var other = Another();
        try
        {
            var started = OperatingSystem.IsLinux() ? File.ReadAllText($"/proc/{other.Id}/stat").Split(") ")[^1].Split(' ')[19]
                : other.StartTime.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
            await LeaveBehind(store, other.Id, started);
            Assert.Equal(SessionContextTurnState.Running, (await log.HolderAsync(Work))!.State);
            Assert.Equal(SessionContextLog.HeldSubtype, End(await Ask(log, Agent("codex", new ScriptedAgentSession()), "Go on.")).Subtype);
        }
        finally
        {
            other.Kill(entireProcessTree: true);
            await other.WaitForExitAsync().WaitAsync(Soon);
        }

        Assert.Null(await log.HolderAsync(Work));
        var newcomer = new ScriptedAgentSession([Ok("x", "On it.")]);
        await Ask(log, Agent("codex", newcomer), "Go on.");
        Assert.Contains("asked of claude, and no finished answer is recorded) Send the letters.", newcomer.Received[0].Prompt);
        Assert.Contains("(the process that ran this turn was gone before the turn ended)", newcomer.Received[0].Prompt);
        Assert.Contains("call c1) Bash {}", newcomer.Received[0].Prompt);
    }

    private static string[] Stat(int id) => File.ReadAllText($"/proc/{id}/stat").Split(") ")[^1].Split(' ');

    [SkippableFact] // the first process of a container may collect nobody, and the system then goes on knowing the number of one that was killed
    public async Task A_process_that_ended_and_was_never_collected_holds_nothing()
    {
        Skip.IfNot(OperatingSystem.IsLinux(), "only Linux keeps an ended process under its number until its parent collects it");
        await using var sp = Host();
        var (log, store) = (Log(sp), sp.GetRequiredService<IConversationStore>());
        // the shell starts one, and then becomes a program that waits for nobody
        using var parent = Process.Start(new ProcessStartInfo("sh", ["-c", "sleep 60 & echo $!; exec sleep 60"]) { UseShellExecute = false, RedirectStandardOutput = true })!;
        try
        {
            var id = int.Parse((await parent.StandardOutput.ReadLineAsync().WaitAsync(Soon))!, System.Globalization.CultureInfo.InvariantCulture);
            await LeaveBehind(store, id, Stat(id)[19]);
            Assert.Equal(SessionContextTurnState.Running, (await log.HolderAsync(Work))!.State);

            using (var it = Process.GetProcessById(id)) it.Kill();
            await Until(() => Task.FromResult(Stat(id)[0] == "Z"));

            Assert.Null(await log.HolderAsync(Work));
            Assert.Equal("On it.", End(await Ask(log, Agent("codex", new ScriptedAgentSession([Ok("x", "On it.")])), "Go on.")).FinalText);
        }
        finally
        {
            parent.Kill(entireProcessTree: true);
        }
    }

    [Theory]
    [InlineData(true)]    // the number was given out again
    [InlineData(false)]   // no such process
    public async Task A_number_that_means_another_process_by_now_holds_nothing(bool reused)
    {
        await using var sp = Host();
        await LeaveBehind(sp.GetRequiredService<IConversationStore>(), reused ? Environment.ProcessId : int.MaxValue - 1, "1");

        Assert.Null(await Log(sp).HolderAsync(Work));
        // the same agent goes on in its own conversation, and is told of the step once
        var session = new ScriptedAgentSession([Ok("s-1", "I see.")], [Ok("s-1", "Yes.")]);
        await Ask(Log(sp), Agent("claude", session), "What now?");
        Assert.Equal("s-1", session.Received[0].ResumeToken);
        Assert.Contains("BEGUN AND NEVER ANSWERED", session.Received[0].Prompt);
        Assert.Null(await Log(sp).HolderAsync(Work));
    }

    [Fact]
    public async Task What_a_turn_was_asked_before_its_agent_said_anything_is_told_again()
    {
        await using var sp = Host();
        var log = Log(sp);
        var session = new ScriptedAgentSession([new SessionStarted("s-1"), Ok("s-1", "Hello.")], [Ok("s-1", "Yes.")]);
        await Ask(log, Agent("claude", session), "Hello.");
        await LeaveBehind(sp.GetRequiredService<IConversationStore>(), int.MaxValue - 1, "1", asked: false);
        await log.AppendAsync(Work, new(SessionContextKind.Work, "Book the hall.") { Conversation = new("claude", "cli") });

        await Ask(log, Agent("claude", session), "Are you there?");

        Assert.Equal("s-1", session.Received[1].ResumeToken);
        Assert.Contains("no finished answer is recorded) work: Book the hall.", session.Received[1].Prompt);
    }

    [Theory]
    [InlineData("another-machine", null)]
    [InlineData(null, "another-container")]
    public async Task Nobody_guesses_about_another_machine_and_the_host_decides(string? machine, string? space)
    {
        await using var sp = Host(b => b.AddTool(_ => new RecoverableFunctionTool("send", (_, _) => Task.FromResult("sent"), (_, _) => Task.FromResult(ToolCallFate.NotDone))));
        var (log, store) = (Log(sp), sp.GetRequiredService<IConversationStore>());
        await LeaveBehind(store, Environment.ProcessId, "1", machine, space);
        await store.AppendMessageAsync(Work, SessionContextLog.EntryKind, "send {}", """{"kind":"Step","author":"Agent","subject":"send","unfinished":true,"tool":"send","arguments":"{}"}""");
        Assert.Equal(SessionContextTurnState.Unknown, (await log.HolderAsync(Work))!.State);

        var newcomer = new ScriptedAgentSession([Ok("x", "On it.")], [Ok("x", "Yes.")]);
        var refused = End(await Ask(log, Agent("codex", newcomer), "Go on."));
        Assert.EndsWith(", and nobody here can tell whether that still runs.", refused.Diagnostic);

        Assert.Equal("On it.", End(await Ask(log, Agent("codex", newcomer), "Go on.", takeOver: true)).FinalText);
        Assert.Contains("(taken over while nobody could tell whether it still ran)", newcomer.Received[0].Prompt);
        // it may still be at it, so nothing it began is said not to have been done, now or later
        await Ask(log, Agent("codex", newcomer), "And now?");
        Assert.Contains((await log.ReadAsync(Work)).Live, e => e is { Text: "send {}", Unfinished: true });
    }

    private const string First = "pid:[4026531836]";      // what every Linux system calls the namespace it starts with
    private const string Container = "pid:[4026532267]";  // and what each of them may call its first container's

    [Fact] // two systems of one name over one database: each has a process 1, and would find the other's turn gone
    public void Two_systems_of_one_name_do_not_share_the_numbers_of_their_processes()
    {
        Assert.NotEqual(TurnProcess.LinuxSpace(First, "id-a", "boot-a"), TurnProcess.LinuxSpace(First, "id-b", "boot-b"));
        Assert.NotEqual(TurnProcess.LinuxSpace(Container, null, "boot-a"), TurnProcess.LinuxSpace(Container, null, "boot-b"));
        // an id that is part of an image is the same in every container made of it
        Assert.NotEqual(TurnProcess.LinuxSpace(Container, "image", "boot-a"), TurnProcess.LinuxSpace(Container, "image", "boot-b"));
        Assert.NotEqual(TurnProcess.LinuxSpace(First, null, "boot-a"), TurnProcess.LinuxSpace(First, "uninitialized", "boot-b"));
        Assert.NotEqual(TurnProcess.LinuxSpace(First, "id-a", "boot-a"), TurnProcess.LinuxSpace(Container, "id-a", "boot-a"));
    }

    [Fact]
    public void A_system_that_was_started_again_is_the_same_one_and_its_id_is_not_written_down()
    {
        var before = TurnProcess.LinuxSpace(First, "id-a", "boot-a");
        Assert.Equal(before, TurnProcess.LinuxSpace(First, "id-a", "boot-b"));   // so what it ran before is known to be gone
        Assert.DoesNotContain("id-a", before);
        Assert.Equal(TurnProcess.LinuxSpace(Container, null, "boot-a"), TurnProcess.LinuxSpace(Container, null, "boot-a"));
        Assert.StartsWith("linux", TurnProcess.LinuxSpace(null, null, null));
    }

    // ── asked to hand over ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Asked_to_hand_over_it_finishes_the_step_it_is_in_and_lets_go()
    {
        await using var here = Host();
        await using var there = Host(store: here.GetRequiredService<IConversationStore>(), keys: here.GetRequiredService<IKeyValueStore>());
        var live = new LiveSession();
        var going = Ask(Log(here), Agent("claude", live), "Send the letters.", by: "Mei");
        live.Say(new SessionStarted("s-1"), new PlanUpdated([new PlanEntry("tell the hall", PlanEntryStatus.Pending)]), new ToolCall("Bash", "{}", "c1"));
        await Running(Log(here), SessionContextKind.Step, "Bash");

        var asking = Log(there).AskToHandOverAsync(Work, "Tom");
        await Task.Delay(1500);                                        // it has heard by now, and the step is still running
        Assert.False(asking.IsCompleted || going.IsCompleted);
        live.Say(new ToolResult("c1", "sent, receipt 17", false));

        await asking.WaitAsync(Soon);
        var ended = End(await going.WaitAsync(Soon));
        Assert.Equal((SessionContextLog.HandedOverSubtype, "The work was handed over, as Tom asked."), (ended.Subtype, ended.Diagnostic));

        var newcomer = new ScriptedAgentSession([Ok("x", "On it.")]);
        await Log(there).Open(Work, Agent("codex", newcomer), by: "Tom").StreamAsync(new AgentSessionOptions { Prompt = "" }).ToListAsync();
        var told = newcomer.Received[0].Prompt;
        Assert.DoesNotContain("NEVER ANSWERED", told);                 // that is what asking buys over stopping it
        Assert.Contains("Bash {} -> sent, receipt 17", told);
        Assert.Contains("[ ] tell the hall", told);
        Assert.Contains("(handed over, as Tom asked)", told);
        Assert.Empty(await here.GetRequiredService<IKeyValueStore>().ListKeysAsync("lyntai:session-context:"));
    }

    [Fact]
    public async Task Asked_between_two_steps_it_lets_go_at_once_and_one_that_ends_by_itself_keeps_its_own_end()
    {
        await using var sp = Host();
        var log = Log(sp);
        var live = new LiveSession();
        var going = Ask(log, Agent("claude", live), "Think.");
        live.Say(new SessionStarted("s-1"), new TextDelta("Let me see"));
        await Until(async () => await log.HolderAsync(Work) is not null && live.Received is not null);
        await log.AskToHandOverAsync(Work).WaitAsync(Soon);
        Assert.Equal(SessionContextLog.HandedOverSubtype, End(await going.WaitAsync(Soon)).Subtype);

        var last = new LiveSession();
        var other = Ask(log, Agent("claude", last), "And now?");
        last.Say(new ToolCall("Bash", "{}", "c1"));
        await Running(log, SessionContextKind.Step, "Bash");
        var asking = log.AskToHandOverAsync(Work, "Tom");
        last.Say(new ToolResult("c1", "ok", false), Ok("s-1", "Finished."));
        await asking.WaitAsync(Soon);
        Assert.Equal("Finished.", End(await other.WaitAsync(Soon)).FinalText);
    }

    /// <summary>A key-value store whose reads fail while it is away, as a database that is started again does.</summary>
    private sealed class AwayKeys(IKeyValueStore inner) : IKeyValueStore
    {
        private int _missed;
        public bool Away { get; set; }
        public int Missed => _missed;

        public Task<string?> GetAsync(string key, CancellationToken ct = default)
        {
            if (!Away) return inner.GetAsync(key, ct);
            Interlocked.Increment(ref _missed);
            throw new IOException("the connection was closed");
        }

        public Task SetAsync(string key, string value, CancellationToken ct = default) => inner.SetAsync(key, value, ct);
        public Task DeleteAsync(string key, CancellationToken ct = default) => inner.DeleteAsync(key, ct);
        public Task<IReadOnlyList<string>> ListKeysAsync(string? prefix = null, CancellationToken ct = default) => inner.ListKeysAsync(prefix, ct);
    }

    [Fact]
    public async Task A_store_that_was_away_for_a_moment_leaves_a_turn_that_can_still_be_asked()
    {
        await using var plain = Host();
        var keys = new AwayKeys(plain.GetRequiredService<IKeyValueStore>());
        await using var sp = Host(store: plain.GetRequiredService<IConversationStore>(), keys: keys);
        var log = Log(sp);
        var live = new LiveSession();
        var going = Ask(log, Agent("claude", live), "Think.");
        await Until(() => Task.FromResult(live.Received is not null));

        keys.Away = true;
        await Until(() => Task.FromResult(keys.Missed >= 2));          // it looked again after the first time it could not
        keys.Away = false;

        await log.AskToHandOverAsync(Work, "Tom").WaitAsync(Soon);
        Assert.Equal(SessionContextLog.HandedOverSubtype, End(await going.WaitAsync(Soon)).Subtype);
    }

    [Theory] // another process goes by the record alone, and this one may live for months
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_end_of_a_turn_the_store_would_not_take_is_said_once_it_does_and_not_in_a_thread_that_was_deleted(bool deleted)
    {
        await using var plain = Host();
        var store = plain.GetRequiredService<IConversationStore>();
        var (away, missed) = (false, 0);
        await using var sp = Host(store: new HookedConversationStore(store, (_, _) =>
        {
            if (!Volatile.Read(ref away)) return Task.CompletedTask;
            Interlocked.Increment(ref missed);
            throw new IOException("the connection was closed");
        }));
        var live = new LiveSession();
        var going = Ask(Log(sp), Agent("claude", live), "Send the letters.");
        live.Say(new ToolCall("Bash", "{}", "c1"));
        await Running(Log(sp), SessionContextKind.Step, "Bash");

        Volatile.Write(ref away, true);
        live.Say(new ToolResult("c1", "sent", false));
        await Assert.ThrowsAsync<IOException>(() => going.WaitAsync(Soon));   // what could not be kept is not handed on
        async Task<int> Ends() => (await store.GetMessagesAsync(Work)).Count(m => m is { Kind: SessionContextLog.TurnKind, Payload: "over" });
        Assert.Equal(0, await Ends());
        if (deleted) await store.DeleteThreadAsync(Work);
        Volatile.Write(ref away, false);

        if (!deleted)
        {
            await Until(async () => await Ends() == 1);
            return;
        }
        await Task.Delay(2000);
        Assert.Null(await store.GetThreadAsync(Work));
    }

    [Fact]
    public async Task Who_asks_decides_how_long_to_wait_and_takes_the_request_back()
    {
        await using var sp = Host();
        await Log(sp).AskToHandOverAsync(Work, "Tom");                 // nobody is at work: nothing to wait for
        await LeaveBehind(sp.GetRequiredService<IConversationStore>(), 1, "1", "another-machine");
        using var patience = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Log(sp).AskToHandOverAsync(Work, "Tom", patience.Token));

        Assert.Empty(await sp.GetRequiredService<IKeyValueStore>().ListKeysAsync("lyntai:session-context:"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new SessionContextLog(sp.GetRequiredService<IConversationStore>()).AskToHandOverAsync(Work));
    }

    // ── the application's own tools ─────────────────────────────────────────────────────────────────

    /// <summary>A tool with a book of its own: it writes the key down with what it does, in one go.</summary>
    private sealed class PostOffice
    {
        public Dictionary<string, string> Sent { get; } = [];
        public Func<CancellationToken, Task> AfterSending { get; set; } = _ => Task.CompletedTask;
        public Func<CancellationToken, Task> BeforeSending { get; set; } = _ => Task.CompletedTask;

        public ITool Tool => new RecoverableFunctionTool("send_letters", async (call, ct) =>
        {
            await BeforeSending(ct);
            Sent.Add(call.Key, $"sent, receipt {Sent.Count + 1}");
            await AfterSending(ct);
            return Sent[call.Key];
        }, (call, _) => Task.FromResult(Sent.TryGetValue(call.Key, out var receipt) ? ToolCallFate.Done(receipt) : ToolCallFate.NotDone));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_step_cut_off_is_looked_up_by_the_application_and_the_agent_is_told_what_became_of_it(bool acted)
    {
        var post = new PostOffice();
        await using var sp = Host(b => b.AddTool(_ => post.Tool)
            .AddBridgeProvider("model", (_, _) => Task.FromResult(new TextResponse("""{"tool":"send_letters","arguments":{"to":"all"}}""", ProviderVerdict.Ok)))
            .UseDefaultCandidates("model"));
        var log = Log(sp);
        using var stop = new CancellationTokenSource();
        async Task Stop(CancellationToken ct) { await stop.CancelAsync(); ct.ThrowIfCancellationRequested(); }
        if (acted) post.AfterSending = Stop; else post.BeforeSending = Stop;

        // a loop in this process that is not an agent's session: the log keeps its turn, tools and all
        var loop = sp.GetRequiredService<IToolLoop>().StreamAsync(new TextRequest { Messages = [TextMessage.User("Send them.")] }, ct: stop.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await log.RecordAsync(Work, new("own", "loop"), loop, ct: stop.Token).ToListAsync());
        Assert.Single((await log.ReadAsync(Work)).LeftOff);
        Assert.Equal(acted ? 1 : 0, post.Sent.Count);

        var newcomer = new ScriptedAgentSession([new SessionStarted("s"), Ok("s", "I see.")], [Ok("s", "Yes.")]);
        await Ask(log, Agent("claude", newcomer), "What now?");

        var line = newcomer.Received[0].Prompt.Split('\n').Single(l => l.Contains("send_letters"));
        Assert.Contains("(the application, ", line);
        Assert.EndsWith(acted ? "send_letters {\"to\":\"all\"} -> sent, receipt 1" : "send_letters {\"to\":\"all\"} -> not done: nothing of it happened", line);
        Assert.DoesNotContain("NEVER ANSWERED", newcomer.Received[0].Prompt);
        Assert.DoesNotContain((await log.ReadAsync(Work)).LeftOff, e => e.Kind == SessionContextKind.Step);
        Assert.Equal("send_letters", (await log.ReadAsync(Work)).Live.Single(e => e.Kind == SessionContextKind.Step).Tool);
        await Ask(log, Agent("claude", newcomer), "And now?");
        Assert.Equal("And now?", newcomer.Received[1].Prompt);         // told once
        Assert.Equal(acted ? 1 : 0, post.Sent.Count);                  // and nothing was done to find it out
    }

    [Fact] // it saw its own call go out, and not what came of it
    public async Task The_same_agent_in_its_own_conversation_is_told_too()
    {
        await using var sp = Host(b => b.AddTool(_ => new RecoverableFunctionTool("send", (_, _) => Task.FromResult(""), (call, _) => Task.FromResult(ToolCallFate.Done($"looked up {call.Key} {call.ArgumentsJson}")))));
        var store = sp.GetRequiredService<IConversationStore>();
        await LeaveBehind(store, int.MaxValue - 1, "1");
        await store.AppendMessageAsync(Work, SessionContextLog.EntryKind, "send {}",
            """{"kind":"Step","author":"Agent","subject":"send","unfinished":true,"tool":"send","arguments":"{}","provider":"claude","door":"cli","session":"s-1"}""");
        var session = new ScriptedAgentSession([Ok("s-1", "I see.")]);

        await Ask(Log(sp), Agent("claude", session), "What now?");

        Assert.Equal("s-1", session.Received[0].ResumeToken);
        var line = session.Received[0].Prompt.Split('\n').Single(l => l.Contains("looked up"));
        Assert.StartsWith("> [", line);                                // what a tool answered is never the host's own word
        Assert.Contains("] (the application, ", line);
        Assert.EndsWith($"step: send {{}} -> looked up {Work}/e4 {{}}", line);
    }

    [Theory]
    [InlineData("cannot tell")]
    [InlineData("throws")]
    [InlineData("no such tool any more")]
    public async Task What_the_application_cannot_tell_stays_unknown(string how)
    {
        await using var sp = Host(b =>
        {
            if (how != "no such tool any more")
                b.AddTool(_ => new RecoverableFunctionTool("send", (_, _) => Task.FromResult(""), (_, _) => how == "throws" ? throw new IOException("the post office is shut") : Task.FromResult(ToolCallFate.Unknown)));
        });
        await sp.GetRequiredService<IConversationStore>().CreateThreadAsync(Work);
        await sp.GetRequiredService<IConversationStore>().AppendMessageAsync(Work, SessionContextLog.EntryKind, "send {}", """{"kind":"Step","author":"Agent","subject":"send","unfinished":true,"tool":"send"}""");

        Assert.True(Assert.Single((await Log(sp).SettleAsync(Work)).Live).Unfinished);
    }

    [Fact]
    public async Task While_a_turn_runs_nothing_it_does_is_asked_about()
    {
        var askedAbout = 0;
        await using var sp = Host(b => b.AddTool(_ => new RecoverableFunctionTool("send", (_, _) => Task.FromResult(""), (_, _) => { askedAbout++; return Task.FromResult(ToolCallFate.NotDone); })));
        var live = new LiveSession();
        var going = Ask(Log(sp), Agent("claude", live), "Send.");
        await Until(() => Task.FromResult(live.Received is not null));
        await sp.GetRequiredService<IConversationStore>().AppendMessageAsync(Work, SessionContextLog.EntryKind, "send {}", """{"kind":"Step","author":"Agent","subject":"send","unfinished":true,"tool":"send"}""");

        await Log(sp).SettleAsync(Work);
        Assert.Equal(0, askedAbout);

        live.Say(Ok("s", "x"));
        await going.WaitAsync(Soon);
        await Log(sp).SettleAsync(Work);
        Assert.Equal(1, askedAbout);
    }

    [Fact] // the call reaches the application over MCP, on another thread than the agent's words, and is still one step of this turn
    public async Task An_agent_served_the_applications_tools_leaves_one_step_a_call_and_a_stop_waits_for_the_one_that_runs()
    {
        var post = new PostOffice();
        await using var sp = Host(b => b.AddTool(_ => post.Tool).AddMcpToolHost(o => o.ServerName = "hall"));
        var log = Log(sp);
        var agent = new CallingSession("send_letters", """{"to":"all"}""");

        var events = await log.Open(Work, Agent("claude", agent), toolsFor: ProviderConsumers.Default).StreamAsync(new AgentSessionOptions { Prompt = "Send them." }).ToListAsync();
        Assert.Contains("receipt 1", End(events).FinalText);
        var context = await log.ReadAsync(Work);
        Assert.Equal("""send_letters {"to":"all"} -> sent, receipt 1""", Assert.Single(context.Live, e => e.Kind == SessionContextKind.Step).Text);
        Assert.Equal("toolu_1", context.Live.Single(e => e.Kind == SessionContextKind.Step).Reference);
        Assert.Empty(context.LeftOff);

        // stopped while the application's own tool runs: the turn ends when the tool has, and what it did is known without asking
        using var stop = new CancellationTokenSource();
        var let = new TaskCompletionSource();
        post.BeforeSending = async _ => { await stop.CancelAsync(); await let.Task; };   // a tool that does not listen
        var stopping = log.Open(Work, Agent("claude", agent), toolsFor: ProviderConsumers.Default).StreamAsync(new AgentSessionOptions { Prompt = "Again." }, stop.Token).ToListAsync().AsTask();
        await Until(() => Task.FromResult(stop.IsCancellationRequested));
        await Task.Delay(200);
        Assert.False(stopping.IsCompleted);
        Assert.NotNull(await log.HolderAsync(Work));
        let.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stopping.WaitAsync(Soon));
        Assert.Null(await log.HolderAsync(Work));

        await log.SettleAsync(Work);
        Assert.Equal(["sent, receipt 1", "sent, receipt 2"], (await log.ReadAsync(Work)).Live.Where(e => e.Kind == SessionContextKind.Step).Select(e => e.Text.Split(" -> ")[^1]));
    }

    /// <summary>An agent that finds the application's tool among the servers it was named, words the call as the claude CLI does, and calls it.</summary>
    private sealed class CallingSession(string tool, string arguments) : IAgentSession
    {
        public async IAsyncEnumerable<AgentStreamEvent> StreamAsync(AgentSessionOptions options, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            var server = Assert.Single(options.McpServers);
            await using var client = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri(server.Url!), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {server.AuthToken}" },
            }), cancellationToken: ct);
            var served = (await McpToolset.FromClientAsync(client, ct: ct)).Single(t => t.Name == tool);
            yield return new SessionStarted("s-1");
            yield return new ToolCall($"mcp__{server.Name}__{tool}", arguments, "toolu_1");
            var answer = await served.InvokeAsync(arguments, ct);
            yield return new ToolResult("toolu_1", answer, false);
            yield return Ok("s-1", answer);
        }
    }

    [Fact]
    public async Task A_door_that_takes_no_server_is_served_none_and_a_host_with_no_tool_server_is_told()
    {
        await using var sp = Host(b => b.AddTool(_ => new PostOffice().Tool).AddMcpToolHost());
        var session = new ScriptedAgentSession([Ok("s", "ok")]);
        await Log(sp).Open(Work, Agent("own", session, new AgentAbility(AgentAbilities.McpServers, AgentSupport.Unsupported, AgentAbilitySource.Declared)), toolsFor: ProviderConsumers.Default)
            .StreamAsync(new AgentSessionOptions { Prompt = "Hello." }).ToListAsync();
        Assert.Empty(session.Received[0].McpServers);

        await using var bare = Host();
        Assert.Throws<InvalidOperationException>(() => Log(bare).Open(Work, Agent("claude", session), toolsFor: ProviderConsumers.Default));
    }

    [Fact]
    public async Task A_call_that_cannot_be_written_down_does_not_run()
    {
        var post = new PostOffice();
        ToolCallScope.Current = new Shut();
        var result = await ToolInvocation.InvokeGatedAsync(post.Tool, "{}", guards: null);

        Assert.Empty(post.Sent);
        Assert.StartsWith("error: not run", result.Observation);
    }

    private sealed class Shut : IToolCallJournal
    {
        public Task<RecordedToolCall> BeginAsync(string tool, string argumentsJson, string? callId) => throw new IOException("the disk is full");
        public Task EndAsync(RecordedToolCall call, string? observation) => Task.CompletedTask;
    }

    [Fact]
    public async Task A_recoverable_tool_runs_as_any_other_where_nothing_is_kept()
    {
        var post = new PostOffice();
        Assert.Equal("sent, receipt 1", await post.Tool.InvokeAsync("{}"));
        Assert.Equal("sent, receipt 2", (await ToolInvocation.InvokeGatedAsync(post.Tool, "{}", guards: null)).Observation);
        Assert.Equal(2, post.Sent.Keys.Distinct().Count());
    }

    // ── going on, and finding what was left off ─────────────────────────────────────────────────────

    [Fact]
    public async Task With_no_new_words_the_work_goes_on_and_nobody_is_said_to_have_asked()
    {
        await using var sp = Host();
        var log = Log(sp);
        await Assert.ThrowsAsync<ArgumentException>(() => Ask(log, Agent("codex", new ScriptedAgentSession()), " "));
        var limited = new SessionEnded(ProviderVerdict.RateLimited, true, null, "s-1", null, null) { Failure = new AgentFailure(AgentFailureKind.Limit, "test") };
        var first = new ScriptedAgentSession([new SessionStarted("s-1"), limited]);
        var second = new ScriptedAgentSession([new SessionStarted("x-9"), Ok("x-9", "The letters are out.")], [Ok("x-9", "Yes.")]);

        // one agent has reached its limit, so the next goes on: the person said it once
        await Ask(log, Agent("claude", first), "Send the letters.", by: "Mei");
        Assert.Equal("Send the letters.", Assert.Single((await log.ReadAsync(Work)).LeftOff).Text);
        await log.AppendAsync(Work, new(SessionContextKind.Decided, "Two stamps each."));
        await Ask(log, Agent("codex", second), "");

        var context = await log.ReadAsync(Work);
        Assert.Equal("Send the letters.", Assert.Single(context.Entries, e => e.Kind == SessionContextKind.Work).Text);
        Assert.EndsWith("\nNEW REQUEST FROM THE HOST\n" + SessionContextLog.GoOn, second.Received[0].Prompt);
        Assert.Contains("asked of claude, and no finished answer is recorded) Send the letters.", second.Received[0].Prompt);
        Assert.Empty(context.LeftOff);                                 // whoever finished it, it is finished

        await log.AppendAsync(Work, new(SessionContextKind.Decided, "Not on Sunday."));
        await Ask(log, Agent("codex", second), "Good.");
        Assert.Equal("x-9", second.Received[1].ResumeToken);
        Assert.Contains("Not on Sunday.", second.Received[1].Prompt);
        foreach (var told in new[] { "Send the letters.", "Two stamps each.", "handed to codex" })
            Assert.DoesNotContain(told, second.Received[1].Prompt);    // it was told, though nobody asked it anything then
    }

    [Fact]
    public async Task What_was_left_off_is_found_after_a_restart_and_nothing_else()
    {
        await using var sp = Host();
        var (log, store) = (Log(sp), sp.GetRequiredService<IConversationStore>());
        await store.CreateThreadAsync("a chat of the application's own");
        await store.AppendMessageAsync("a chat of the application's own", "user", "hello");
        async Task Turn(string work, params AgentStreamEvent[] events) =>
            await log.Open(work, Agent("claude", new ScriptedAgentSession(events))).StreamAsync(new AgentSessionOptions { Prompt = $"Do {work}." }).ToListAsync();
        await Turn("done", new PlanUpdated([new PlanEntry("x", PlanEntryStatus.Completed)]), Ok("s", "Done."));
        await Turn("listed", new PlanUpdated([new PlanEntry("x", PlanEntryStatus.Completed), new PlanEntry("y", PlanEntryStatus.Pending)]), Ok("s", "Half."));
        await Turn("cut", new ToolCall("Bash", "{}", "c"));
        await LeaveBehind(store, 1, "1", "another-machine");

        var found = await log.LeftOffAsync().ToListAsync();

        Assert.Equal([Work, "cut", "listed"], found.Select(f => f.ContextId).OrderBy(i => i == Work ? 0 : i == "cut" ? 1 : 2));
        Assert.Equal(SessionContextTurnState.Unknown, found.Single(f => f.ContextId == Work).Holder!.State);
        Assert.Equal([SessionContextKind.Work, SessionContextKind.Step], found.Single(f => f.ContextId == "cut").Context.LeftOff.Select(e => e.Kind));
        Assert.Equal("[x] x\n[ ] y", Assert.Single(found.Single(f => f.ContextId == "listed").Context.LeftOff).Text);

        // a person closes each of them with a word
        foreach (var left in found.Single(f => f.ContextId == "cut").Context.LeftOff)
            await log.AppendAsync("cut", new(left.Kind, "never mind") { By = "Mei", Supersedes = left.Id });
        Assert.DoesNotContain(await log.LeftOffAsync().ToListAsync(), f => f.ContextId == "cut");
    }

    [Fact]
    public async Task A_turn_that_cannot_be_read_is_named()
    {
        await using var sp = Host();
        var store = sp.GetRequiredService<IConversationStore>();
        await store.CreateThreadAsync(Work);
        await store.AppendMessageAsync(Work, SessionContextLog.TurnKind, "begun", "{}");

        Assert.Contains("Entry 1", (await Assert.ThrowsAsync<FormatException>(() => Log(sp).HolderAsync(Work))).Message);
    }
}
