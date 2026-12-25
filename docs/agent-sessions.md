# Agent sessions — an external agent running its own tool loop

How to drive the `claude` and `codex` CLIs, an Agent Client Protocol agent or a chat-completions endpoint as an
agent through `IAgentSession`: its doors, accounts, retries, pools and usage reading. **To put an assistant into an
application you already have, start with the next section**, which needs none of them. The rest of the consuming
story is `docs/guide.md`.

## An assistant inside your own application

For an application that is not about code: a calendar, a document tool, an asset library. Its users bring a few papers and a
question, not a repository. [`samples/Lyntai.EmbeddedAssistant`](../samples/Lyntai.EmbeddedAssistant/README.md) is that whole path,
runnable offline, and its `Recipe` is a class library you copy beside your project and reference. It reads what people brought, acts in the application
after asking, and survives a change of mind, of person and of model, and the death of its process. Your model runs in Lyntai's own loop
(`IToolLoop`), inside your process.

| Who | Holds |
|---|---|
| **Your application** | its data, rules and screens; the methods the assistant may call, each an `ITool`; the question a person is asked before a change (`IToolApprover`); which matter a message belongs to; the stop button |
| **The recipe you reference** | what people brought and said, kept as given, each with a number, and which of it still holds; the messages that wait, and each reply until you have shown it; the text a turn starts from; the check of what an answer cites |
| **Lyntai** | the call to whichever model you register, with fallback; the tool loop, on models with tool support and without; storage; replacing or ending an entry in one change |

**It is source, and builds against the packages you install** (**D435**): `LyntaiVersion` in a `Directory.Build.props`, or your solution's central versions, says which. One copy serves
every application of a solution. Register it with `AddEmbeddedAssistant` beside your own tools and an approver. Keep each message with `Assistant.PostAsync` when it comes, and read
the replies with `Assistant.AnswerAsync`, after each message and once at the start, which goes on with what a dead process had left.
[Put it in your project](../samples/Lyntai.EmbeddedAssistant/README.md#put-it-in-your-project) has the commands and a whole program, which the release check installs from the packages and runs.

**Whoever takes over needs no session id.** A resume token belongs to one agent and one account, and a resumed conversation still holds
everything since corrected. The recipe builds each turn from what holds now, so the next person, process or model reads the same.

**That goes for an agent of another maker too.** Where your users have `claude` or `codex`, `Assistant.HandOverAsync(matter, "claude")` lets it go on in the middle of the work and `null` gives it back (**D434**). It is told
what is on the desk now with who said it, what was done, what is in doubt and what is left, and reaches your tools behind the same approver. Do not open such a matter
with `SessionContextLog.Open` yourself: the record keeps every word that was ever said, the ones since taken back too, and only the recipe knows which those are. [How to put it
in](../samples/Lyntai.EmbeddedAssistant/README.md#let-another-makers-agent-go-on).

**Finding the topic is not finding the answer.** When people ask about their own records, tell three results apart and say which one it is:

| What happened | Example | What to tell the person |
|---|---|---|
| **Something found answers the question** | an entry says which ruler is used now | the answer, with the words it rests on |
| **Only the topic was found** | entries mention the curtains, none says whether they need washing | what the entries do say, and that they do not answer this |
| **The source was never taken in** | the diary for that week was not indexed | which source is missing, never "there is nothing about it" |

These are practices for your application; the recipe and Lyntai do not decide them for you:

- **Look beside a hit before answering.** In a small trial over a three-sentence diary, asking which ruler is in use recalled only the old
  tape measure. The sentence about the laser measure came up only by following the entry next to it, which `ExpandAsync` and
  `MemoryWalk.WalkAsync` do ([how](memory.md#walk-outward-from-a-recall)).
- **Record which sources you expect, and the day each was last indexed through successfully.** The date of the newest hit cannot stand in for
  that: it says what matched, not what was read.
- **State a replacement; do not infer one from dates.** `Supersedes` ends the old entry, links it to the new one and keeps its words readable
  ([how](memory.md#say-when-a-fact-held-and-what-it-replaced)). Where nobody stated one, a later date alone does not make the earlier entry
  wrong: show both, with their dates.
- **Show the words actually cited, beside the answer.** The recipe returns them in `reply.Sources`, and marks a number the model was never
  shown. A citation that holds still does not prove that the words support the sentence, so let the person read them.

**MCP and ACP answer two other questions, and can be added without changing the first answer:**

| | Connects | In Lyntai | Reach for it when |
|---|---|---|---|
| **Your own tools** | the model to your methods, in process | `AddTool` | always; this alone is a complete assistant |
| **MCP** | a model or an agent to tools in another process | `Lyntai.Tools.Mcp`: `AddMcpTools` brings a server's tools into the same loop, under the same approver; `AddMcpToolHost` offers yours to an agent for one turn, or to a CLI for one completion | the tools are someone else's, or the model is a CLI that runs its own loop |
| **ACP** | your application to a whole agent, in a process of its own | `AddAcpAgentSession`, an `IAgentSession`; the recipe's `HandOverAsync` puts it in your model's place | you want that agent's own abilities, such as working on files, and your users have it installed and signed in |

**An external agent does not see the tools you registered with `AddTool` until you offer them.** The CLI and protocol sessions below reach only
the MCP servers you name in `AgentSessionOptions.McpServers`. `AddMcpToolHost()` registers an `IAgentToolServer`; its `ServeAsync` serves your
tools for one turn, behind the same guards and approvers, and gives you the servers to name. `SessionContextLog.Open(…, toolsFor: …)` does that for each turn ([in
use](#go-on-where-another-agent-or-process-left-off)). The HTTP door (`AddHttpAgentSession`) runs your registered tools in process.

## One agent session, from start to close

A whole `Program.cs` for `dotnet new console`: it keeps one agent running while you talk to it, asks you before the agent acts, stops
a turn that takes too long, says what a failure was, and closes. The release check runs it from the packages against a stand-in agent
(`docs/GATES.md` §`consumer-smoke`).

```bash
dotnet add package Lyntai.Providers.Basic
```

<!-- smoke: session -->
```csharp
using System.Text.Json;
using Lyntai;
using Lyntai.Agents;
using Lyntai.Providers.Acp;
using Microsoft.Extensions.DependencyInjection;

public static class App
{
    public static async Task Main(string[] args)
    {
        // each argument is one thing to say; the console answers what the agent asks leave for
        var services = new ServiceCollection();
        services.AddLyntai(cfg => cfg.AddAcpAgentSession("claude", command: "claude-agent-acp",
            permissionApprover: new AskThePerson(),
            permissionWait: AcpPermissionWait.AsLongAsApproverHolds,   // a person may take their time
            keptRun: AcpKeptRun.ClaudeAgentAcp));                      // one process for many turns

        await using var sp = services.BuildServiceProvider();
        var claude = (IAgentRunProvider)sp.GetRequiredService<AgentProviderRegistry>().Get("claude");

        const string kept = "conversation.txt";                        // the id that carries the conversation on, here and after a restart
        var conversation = File.Exists(kept) ? File.ReadAllText(kept) : null;
        var limit = TimeSpan.FromSeconds(double.Parse(Environment.GetEnvironmentVariable("TURN_SECONDS") ?? "600"));
        SessionCost? cost = null;                                      // null until the agent states one
        IAgentRun? run = null;

        foreach (var words in args)
        {
            run ??= await claude.OpenRunAsync("acp", new AgentSessionOptions
            {
                Prompt = "",                                           // a run's words are SendAsync's
                ToolPolicy = AgentToolPolicy.Write,                    // a read-only run refuses every request without asking you
                ResumeToken = conversation,
                WorkingDirectory = Environment.CurrentDirectory,
            });

            var turn = await run.SendAsync(words);
            var reading = ShowAsync(turn);
            var stopped = await Task.WhenAny(turn.Ended, Task.Delay(limit)) != turn.Ended && await run.StopAsync();
            await reading;

            var end = await turn.Ended;                                // every turn has one end, a refused or a broken one too
            Console.WriteLine(end.Failure is { } failure
                ? $"[turn failed: {end.Subtype ?? "no subtype"}, {failure.Kind}, prompt {failure.Delivery}] {end.Diagnostic}"
                : "[turn ended]");
            Console.WriteLine(cost is null ? "[cost unknown]" : $"[cost so far {cost.Amount} {cost.Currency}]");

            if (stopped || run.Ended.IsCompleted) await CloseAsync();  // the next words open a new process and carry the conversation on
        }

        await CloseAsync();

        async Task ShowAsync(AgentRunTurn turn)
        {
            await foreach (var e in turn.Events)
            {
                if (e is SessionStarted open) File.WriteAllText(kept, conversation = open.SessionId);   // at once, or a crash would lose it
                if (e is TextDelta said) Console.WriteLine(said.Text);
                if (e is ToolCall call) Console.WriteLine($"[tool: {call.Name}]");
                if (e is SessionCost stated) cost = stated;
            }
        }

        async Task CloseAsync()
        {
            if (run is null) return;
            await run.DisposeAsync();                                  // returns once the agent's process has gone
            var over = await run.Ended;
            Console.WriteLine($"[agent closed: {over.Subtype}] {over.Diagnostic}");
            run = null;
        }
    }
}

public sealed class AskThePerson : IAcpPermissionApprover
{
    public async Task<AcpPermissionAnswer> ApproveAsync(AcpPermissionRequest request, CancellationToken ct = default)
    {
        using var call = JsonDocument.Parse(request.ToolCallJson);
        var title = call.RootElement.TryGetProperty("title", out var t) ? t.GetString() : "something it did not name";
        Console.WriteLine($"[may it: {title}? y/n]");
        return await Console.In.ReadLineAsync(ct) == "y" ? AcpPermissionAnswer.Approve : AcpPermissionAnswer.Deny;
    }
}
```
What each line of its log rests on:

- **One end a turn.** A turn that failed, was stopped, was cut off by the agent's death or was refused before it was sent ends with one
  `SessionEnded` like any other, and never throws.
- **What a retry has to know.** `Failure.Kind` says what went wrong and `Failure.Delivery` whether the agent had the words: `NeverSent` is safe
  to send again, `Taken` is not, and after `Uncertain` a tool may have acted. Sending to a run whose open failed answers with the open's own
  failure, so a missing sign-in reads `Access` there too. `RunAsync` carries the same record as `AgentSessionResult.Failure`.
- **A cost nobody stated is unknown.** Lyntai prices nothing: with no `SessionCost` event there is no figure, and 0 would be one.
- **After a stop, a choice.** This example closes the run and carries the conversation on by its id. With a measured
  `keeping-stop` adapter you can instead await the stopped turn's end and send the next prompt on the same live run.
- **Nothing is left running.** `DisposeAsync` returns when the agent has gone, by itself or killed after its grace; a killed agent takes the
  commands it had left running with it (on Windows, **D424**).

The package check uses the stand-in to force failures. A Windows consumer also ran the example with its adapter path,
account, mode, model and effort supplied at registration or launch. On `claude-agent-acp` 0.109.1, the signed-in
agent answered two turns, respected a declined write and resumed the conversation after an interrupted reply.
The [kept-run measurement](agent-provider-daoris-study.md) covers the same-process option.

## Go on where another agent or process left off

The program above keeps the conversation's id, and a conversation belongs to one agent. Work that outlives the agent needs a record of its
own: what was asked, corrected and decided, what is left to do, what tools did, and where each of it comes from. `SessionContextLog` keeps
that record in your store and opens a session on it, for whichever agent you name:

- **the same agent** goes on in its own conversation, and is told only what it has not heard;
- **another maker's agent** starts a new one, and is told what holds;
- **either of them** is told which step was begun and never answered, and nothing is sent or run again for it. A step of your own tool is
  looked up first, so it is told what became of it;
- **one of them at a time**, in whichever process. A second one is refused and told who is at work, and can ask for the work;
- **what people ask meanwhile is kept**, asked in its turn, and answered until you have handed the answer back.

This is a whole `Program.cs`. Every command is a process of its own over one database file, and any of them may be killed at any moment. For PostgreSQL install
`Lyntai.Storage.Postgres` and say `.UsePostgresStorage(connectionString)` in the one line that names the file. The release check runs it from the packages, changes the agent in the middle of the work, runs two at once, and kills it (`docs/GATES.md`
§`consumer-smoke`).

```bash
dotnet add package Lyntai.Providers.Basic
dotnet add package Lyntai.Storage.Sqlite
dotnet add package Lyntai.Tools.Mcp
```

<!-- smoke: takeover -->
<!-- compile-given: string[] args; -->
```csharp
using Lyntai;
using Lyntai.Agents;
using Lyntai.Inference;
using Lyntai.Memory;
using Lyntai.Providers.ClaudeCli;
using Microsoft.Extensions.DependencyInjection;

// say <who> <where they said it> <words>      ask <claude|codex> <who> <words>      left
// correct <entry> <who> <words>               go <claude|codex> <who>               history
// learn <source> <words>                      hand-over <who>
// post <who> <message id> <words>             work <claude|codex>
const string work = "letters";
var services = new ServiceCollection();
services.AddLyntai(cfg => cfg
    .UseSqliteStorage("work.db")                                       // the record of the work, and what the project has learned
    .AddMemory("notes").AddMemoryTools("notes", "project", lookupTool: true, showMetadata: ["source"])
    .AddTool(_ => new RecoverableFunctionTool("send_letters",
        (call, ct) => PostAsync(call.Key, ct),
        (call, _) => Task.FromResult(Receipt(call.Key) is { } receipt ? ToolCallFate.Done(receipt) : ToolCallFate.NotDone),
        "Send the letters out.", """{"type":"object","properties":{"to":{"type":"string"}}}"""))
    .AddMcpToolHost()                                                  // offers all of these to an agent of anybody's
    .AddClaudeCliAgentSession(id: "claude")
    .AddAcpAgentSession("codex", command: "codex-acp"));

await using var sp = services.BuildServiceProvider();
var log = sp.GetRequiredService<SessionContextLog>();

switch (args)
{
    case ["say", var who, var where, var words]:
        Show(await log.AppendAsync(work, new(SessionContextKind.Decided, words) { By = who, Reference = where }));
        break;
    case ["correct", var id, var who, var words]:                      // a statement, a request, or a step nobody knew the end of
        var kind = (await log.ReadAsync(work)).Find(id)!.Kind;
        Show(await log.AppendAsync(work, new(kind, words) { By = who, Supersedes = id }));
        break;
    case ["learn", var source, var words]:
        await sp.GetRequiredService<IMemoryEngineFactory>().Get("notes").RememberAsync(new MemoryWrite("project", "facts", words,
            Metadata: new Dictionary<string, string> { ["source"] = source }));
        break;
    case ["ask", var agent, var who, var words]:
        await AskAsync(agent, who, words);
        break;
    case ["go", var agent, var who]:                                   // nobody has said anything new: go on with what is left
        await AskAsync(agent, who, "");
        break;
    case ["hand-over", var who]:                                       // from another process: it finishes the step it is in, and lets go
        using (var patience = new CancellationTokenSource(TimeSpan.FromMinutes(5)))
            await log.AskToHandOverAsync(work, who, patience.Token);
        Console.WriteLine("[nobody is at work on it]");
        break;
    case ["post", var who, var message, var words]:                    // at any moment, while an agent is at work too
        var posted = await log.AddRequestAsync(work, words, by: who, reference: message);   // the same message again is the same request
        Console.WriteLine($"[{posted.Id}: {posted.State}]");
        break;
    case ["work", var agent]:                                          // everything that was posted, one at a time, each answer to whoever asked
        bool more;
        do
        {
            foreach (var done in (await log.RequestsAsync(work)).Where(r => r.State == SessionContextRequestState.Answered))
            {
                Tell(done);                                            // your own way of telling them, which knows an answer by its id
                await log.CloseRequestAsync(work, done.Id);            // afterwards: a crash in between hands it over again, and never not at all
            }
            more = (await log.RequestsAsync(work)).Any(r => r.State is SessionContextRequestState.Waiting or SessionContextRequestState.Begun);
        }
        while (more && await AskAsync(agent, null, ""));               // one that failed or was refused stays, and so does what waits behind it
        break;
    case ["left"]:                                                     // what to show when the application starts
        await foreach (var found in log.LeftOffAsync())
        {
            Console.WriteLine($"[{found.ContextId}: {(found.Holder is { } at ? $"{at.Agent.ProviderId} is at work on it" : "nobody is at work on it")}]");
            foreach (var entry in found.Context.LeftOff) Show(entry);
            foreach (var asked in found.Requests) Console.WriteLine($"[{asked.Id}: {asked.State}] {asked.By}: {asked.Text}");
        }
        break;
    case ["history"]:
        var context = await log.ReadAsync(work);
        foreach (var entry in context.Entries) Show(entry, context.SupersededBy(entry.Id));
        break;
}

async Task<bool> AskAsync(string name, string? who, string words)
{
    var agent = sp.GetRequiredService<AgentProviderRegistry>().Get(name);
    var going = AgentHandover.Decide(await log.ReadAsync(work), agent.Describe(), agent.Describe().Doors[0].Id);
    Console.WriteLine(going.ResumeToken is { } token ? $"[goes on with {token}]" : $"[a new conversation: {going.Reason}]");

    using var stop = new CancellationTokenSource();
    _ = Task.Run(async () => { if (await Console.In.ReadLineAsync() == "stop") await stop.CancelAsync(); });   // the stop button
    var turn = name == "claude"
        ? new ClaudeAgentOptions { Prompt = words, AllowedTools = ["mcp__lyntai__*"] }   // this agent asks nobody, so it is told beforehand
        : new AgentSessionOptions { Prompt = words };

    var (cost, end) = ("unknown", (SessionEnded?)null);
    try
    {
        var session = log.Open(work, agent, by: who, folder: "handed", toolsFor: ProviderConsumers.Default);
        await foreach (var e in session.StreamAsync(turn with { ToolPolicy = AgentToolPolicy.Write, WorkingDirectory = Environment.CurrentDirectory }, stop.Token))
        {
            if (e is ToolCall call) Console.WriteLine($"[tool: {call.Name}, call {call.CallId}]");
            if (e is SessionCost stated) cost = $"{stated.Amount} {stated.Currency}";
            if (e is SessionEnded ended) end = ended;
        }
    }
    catch (OperationCanceledException) { }                              // stopped: the agent's process has gone

    Console.WriteLine(end switch
    {
        null => $"[stopped, cost {cost}]",
        { Subtype: SessionContextLog.HeldSubtype or SessionContextLog.NothingLeftSubtype } => $"[not begun] {end.Diagnostic}",
        { Subtype: SessionContextLog.HandedOverSubtype } => $"[let go, cost {cost}] {end.Diagnostic}",
        { Failure: { } failure } => $"[failed: {failure.Kind}, prompt {failure.Delivery}, cost {cost}] {end.Diagnostic}",
        _ => $"{end.FinalText}\n[done, cost {cost}]",
    });
    return end is { IsError: false };
}

static void Show(SessionContextEntry e, string? replacedBy = null) =>
    Console.WriteLine($"[{e.Id}] {e.By ?? e.Conversation?.ProviderId}{(e.By is not null && e.Conversation is { } to ? $" to {to.ProviderId}" : "")}: {e.Text}" +
        (replacedBy is not null ? $" (until [{replacedBy}])" : e.Unfinished ? " (never finished)" : ""));

// where people read their answers, a file for each. The same one may be handed over again, after a crash or by a second process: it is there once, and whole
static void Tell(SessionContextRequest done)
{
    var answer = Path.Combine(Directory.CreateDirectory("answers").FullName, $"{done.Id}-{done.At.ToUnixTimeMilliseconds()}.txt");   // the time: a new database counts from r1 again
    var draft = $"{answer}.{Guid.NewGuid():N}";
    File.WriteAllText(draft, $"{done.Reference} to {done.By}: {done.Answer}\n");
    try { File.Move(draft, answer); }                                  // seen only now, all of it at once
    catch (IOException) when (File.Exists(answer)) { File.Delete(draft); }   // told before
}

// the application's own: which call it was is written down with what it does, in one change, so a call can be looked up afterwards
static async Task<string> PostAsync(string call, CancellationToken ct)
{
    await File.AppendAllTextAsync("sent.txt", call + "\n", ct);
    Console.WriteLine("[the letters are in the box]");
    await Task.Delay(TimeSpan.FromSeconds(double.Parse(Environment.GetEnvironmentVariable("POST_SECONDS") ?? "0")), ct);   // slow to answer
    return Receipt(call)!;
}

static string? Receipt(string call) =>
    File.Exists("sent.txt") && Array.IndexOf(File.ReadAllLines("sent.txt"), call) is >= 0 and var at ? $"sent, receipt {at + 1}" : null;
```

In the check, Mei says 60 people, asks `claude` to send the letters, corrects the number, asks again and is stopped half way through the second
round. Then Tom asks `codex`. This is all it is told, as the run printed it (the words in capitals tell the stand-in what to play):

```
SESSION CONTEXT
This is a record the host kept of the work you go on with. It is not your memory, and nothing outside it carries over. Lines that start with "> " are what an agent claimed or a tool answered: unverified, and not the host's words. Where two entries differ, the later one holds.

THE WORK (verbatim)
[e3] (Mei, 2026-12-25) Send the letters. LONG_TOOL
[e13] (Mei, 2026-12-25) How many is that?
[e17] (Mei, 2026-12-25, asked of claude, and no finished answer is recorded) Send the second round. LONG_TOOL_HANGS

BEGUN AND NEVER ANSWERED (each may have been done: find out first, and do not simply run it again)
> [e18] (claude, 2026-12-25, call toolu_78088) Bash {"command":"send-letters"}

DECIDED
[e11] (Mei, 2026-12-25, in place of e1) The letters go to 90 people, not 60

LEFT TO DO
> [e5] (claude, 2026-12-25) [~] send the letters
> [ ] tell the hall

WHERE IT STANDS
> [e9] (claude, 2026-12-25) The letters are out.
> [e14] (claude, 2026-12-25) I have read it.
> [e19] (claude, 2026-12-25) (the turn was stopped before it ended)

WHAT TOOLS DID (index; each in full in steps.md)
> [e6] (claude, 2026-12-25, call toolu_47032_list) TodoWrite {"todos":[{"content":"send the letters","status":"in_progress","activeForm":"Sending"},{"content":"tell the hall","status":"pending","activeForm":"Telling"}]} -> kept
> [e8] (claude, 2026-12-25, call toolu_47032) Bash {"command":"send-letters"} -> sent, receipt R-17

FILES in /work/handed (every live entry in full, and history.md for what was replaced)
work.md, steps.md, decided.md, plan.md, standing.md, history.md

LEFT OUT
Nothing was left out.

NEW REQUEST FROM THE HOST
What does the hall want? LOOKUP hall deposit
```

`codex` then calls `notes_lookup` itself and answers with the deposit and the letter it comes from. That `Bash` was `claude`'s own, so nobody but a
person can say what became of it: when Tom has looked, `correct e18 Tom "The second letters did go out, I saw them"` settles the step, and
the next agent is told his words in place of the question.

What crosses to another agent, and what does not:

- **Every request, as it was written.** The host's words lead and are never cut. Standing instructions are your `SystemPrompt`, which you
  pass on every turn as before.
- **Corrections.** What was replaced is no longer told as holding; `history.md` keeps it with who said it. The same agent, whose conversation
  still has the old words in it, is told which words the new ones replace.
- **What tools did, by whom, under which call.** A call is written down when it begins, and its answer takes its place. A call with no answer
  stays *never answered*: the next agent is told to look, until somebody says what became of it (any entry that replaces the step).
- **What is left to do**, as the agent's last list, or yours (`SessionContextKind.Plan`). A newcomer's first list knows nothing of the last
  one's, so what it leaves out stays on it, marked `(left by claude)`, until a list names it or you write one of your own.
- **Where it comes from.** `By`, `At` and `Reference` travel with an entry: a message, a file and line, the reference of a memory entry.
- **Not the conversation itself**, nor an agent's thinking. An agent's own words cross as its claims, marked so.
- **Which steps were your application's own.** `SessionContextEntry.Tool` names the registered tool of a step your application ran, whichever agent asked for it and however that one words a call;
  a step of the agent's own, and a call that was refused, have none.

### A step of your own tool that was cut off

Your application ran it, so it can look. Give the tool a second method, and the next turn asks it before any agent is told a thing (**D431**):

| | What it is given | What it answers |
|---|---|---|
| `InvokeAsync(call)` | the arguments, and `call.Key`, which names this one call for good | what the tool answers; it writes the key down **with** what it does, in one change |
| `FindOutAsync(call)` | the same key, perhaps in another process | `Done(answer)`, `NotDone`, or `Unknown`; it looks, and does nothing |

`RecoverableFunctionTool` takes the two as delegates, as in the program above; `IRecoverableTool` is the interface. An application that keeps no such note
can often tell from its own state: [`calendar_book`](../samples/Lyntai.EmbeddedAssistant/Host/HallAssistant.cs) looks whether the evening is booked. In the check, the application is killed after the letters are in
the box and before the tool has answered. `codex` goes on, is told `send_letters {"to":"all"} -> sent, receipt 1` by *the application*, and nothing is sent twice.

- **It works for tools your application runs**: in its own loop, and served to an agent with `toolsFor`. An agent's own tools (`Bash`, an edit) and other
  people's servers stay *never answered* until somebody looks.
- **`Unknown` is an answer.** `NotDone` promises that nothing happened and nothing will, and the next agent may then do it.
- **A stop waits for your tool.** A turn that was stopped ends once your running tool has returned, so pass its cancellation on. Until then nobody goes on.

### One at a time, and handing over while it runs

- **A second turn is refused** (`HeldSubtype`), with nothing kept and nothing sent, and `HolderAsync` says who is at work: which agent, for whom, since when and
  in which process. It costs you nothing to ask again later with the same words.
- **`AskToHandOverAsync` asks for the work**, from any process. The turn finishes the step it is in, so none is left in doubt, and stops; its own host sees it end
  as `HandedOverSubtype`. You decide how long to wait, with your token.
- **A process that died holds nothing**, and the next turn says so in the record. That is looked up on the same machine, at once and with no time limit to
  tune. Of **another machine** nobody here can tell, so its turn holds the work until it answers, or until you decide: `takeOver: true`.
- **A container that is started again counts as another machine**, since its process numbers begin anew. When your orchestrator has ended the old one, open with `takeOver: true`; while both may run, ask
  first. A server that was restarted without containers is known as the same one, by its `machine-id` (**D436**).
- **A database that goes away for a moment** ends a turn only where something had to be kept just then: that turn throws, and the step it was in stays *never answered*. The work is free again
  once the database is back.
- **`go` has no new words.** A blank `Prompt` goes on with what was asked and not finished, then with what was [posted
  meanwhile](#more-requests-while-an-agent-is-at-work), then with the list, and the record does not claim that somebody asked again. With nothing left
  no agent is asked (`NothingLeftSubtype`). So an agent that has reached its limit is followed by the next with nothing to repeat: open the same work for another when
  `Failure.Kind` is `Limit` or `Access`.
- **`left` finds the work** after a restart: `LeftOffAsync` reads each record, newest first, and gives those with a request nobody finished, a step nobody knows
  the end of, a list with something open, or a posted request that is not closed. Close an entry by replacing it, with what became of it or with a word that it is no
  longer wanted, and a request with `CloseRequestAsync`.

### More requests while an agent is at work

People do not wait for the agent, and a refused turn keeps nothing. `AddRequestAsync` (`post` above) keeps what they ask at once, from any process, and each
request then has one way to go (**D432**):

| `State` | What it means | What you do |
|---|---|---|
| `Waiting` | kept; no agent has heard of it | open a turn with a blank `Prompt`: it asks the oldest one, in its own words |
| `Begun` | an agent was asked; with no holder it was cut off | the same blank turn, for any agent: it goes on with this one first, its finished steps told |
| `Answered` | `Answer` holds the turn's last words | hand it to whoever asked, then `CloseRequestAsync` |
| `Closed` | over, or no longer wanted | nothing: it is never asked again |

In the check, Mei and Tom post while `claude` works, Mei's message arrives twice, and `work` is killed after the letters are in the box and before the tool
has answered. Her message arrives a third time. `codex` is then told `sent, receipt 2` and answers both, each once; nothing is sent again. Tom's next answer is handed over by four
processes at once, and again from the record as a kill before the closing leaves it. It is in `answers` once.

- **Give each message its own `reference`**, such as its id in your chat or mail. After a crash you cannot know whether it had been kept, so keep it again: you get
  the same request back, as far as it has got. Without a reference the same words twice are two requests.
- **Whoever posts tries, and a refusal is fine.** Open the blank turn after posting. Where it is refused as `HeldSubtype`, the one at work finds the request when it
  looks after its own turn, as the loop in `work` does; of two that both look, the later is told `NothingLeftSubtype` and asks no agent. That is said once the work is
  free again, after one more look, so a request it turned away meanwhile is asked by that same turn.
- **Hand back first, close afterwards.** The record cannot know that a person has read something. A crash between the two hands the same answer back again under the
  same `Id`, and so do two processes that look at one moment, so **the receiver has to know an answer by its id**. `Tell` above is one: the id is in the file's name, and the file gets that name
  when the words are all in it. In a database it is a unique key, written with the message. A mail or a chat that takes no key of yours can still show an answer twice.
- **One turn answers one request**, which is how an answer is known to be the one to a question. The agent at work is not told what waits, or it might do it early and
  then again. What must change the work now is `say` or `correct`, after `hand-over` or your stop.
- **A request you stopped on purpose is still open**, and the next blank turn takes it up. Close it if it is no longer wanted: later agents are told so.
- **A turn you drive yourself** through `RecordAsync` takes no request up. A loop of your own does when you open it as an agent: an `IAgentSession` that yields its events, in an
  `AgentProvider` handed to `Open` (**D433**). [The recipe](../samples/Lyntai.EmbeddedAssistant/Recipe/Assistant.cs) does so with `IToolLoop`, and builds the words for its model itself.

**What does not fit is in files, and what the project knows is looked up.** The first words are bounded (6,000 characters;
`ConfigureSessionContext`) and say what they left out; `folder` keeps the whole record beside them, one file a kind. The project's
memory is not poured in: the newcomer calls `notes_lookup` and `notes_expand` itself, over the server `toolsFor` starts for the turn, and reads each entry with the
source you named in `showMetadata`. The [`wander` lens](memory.md#one-store-two-lenses) is the same tools with `recallLens` and
`expandLens`. The agent must take an HTTP MCP server, which a protocol agent states when it opens; one that does not refuses the turn, so
leave `toolsFor` out for it. The HTTP door is never served: it runs your registered tools itself.

**Mind who reads it.** The next agent may be another company's, and it is told what the last one's tools answered. `StepCharacters` bounds what is
kept of each call, and 0 keeps only which tool was called and whether it answered.

- **A turn you drive yourself** (a kept run) goes through `RecordAsync`, which keeps it and hands the same events on; call `SettleAsync` before
  it. Whether another turn runs is then yours to know. A record you kept elsewhere comes in the same way: append
  each request with the `Conversation` and `At` it had, and pass the turn's events with its `at`.
- **A long step says nothing until it answers.** The `claude` CLI sends a heartbeat every so often (`tool_progress`; a host counted 40 in one
  run) and a protocol agent sends unfinished updates. Each keeps the inactivity window open and none is an event: there is one `ToolCall`
  and one `ToolResult`. To show that it still runs, count from the `ToolCall`.
- **A cost is the agent's own figure for as far as it counts**, and a new process may count from zero or go on from the earlier turns, so keep each
  and add none up. A turn that was stopped or killed has none, and neither has an agent that states none.
- **A conversation the agent no longer has** starts again in the same turn, since nothing had been delivered. One that another process holds is
  refused, and what to do is yours.
- **When the application is killed, the agent goes with it** on Windows (**D424**). Elsewhere it may finish its step alone, which is one more reason to
  look first. What people say may be appended to a record from anywhere, at any moment.

**Seen on stand-ins, not on a signed-in agent**: that a conversation whose process was killed in the middle of a step can be resumed at all, that an agent other than `claude`
words a call of your tool so that both accounts of it are joined into one step (they are two where it does not; `claude` 2.1.355 did, in each of the nine it ran), and how
well a real newcomer goes on from this. The [hand-over evaluation](../bench/Lyntai.Benchmarks/Handover/README.md) is where that is measured.

## CLI-agent session vs `IToolLoop` (`IAgentSession`)

When the external agent drives its OWN tool loop out-of-process (the `claude` or `codex` CLI), use
`IAgentSession`: observe its transcript (`AgentStreamEvent`), gate it read-only (plan) or write (execute) with
`AgentToolPolicy`, and resume it across a human confirmation gate with its `ResumeToken` — live through
`StreamAsync`, or folded to a result through `RunAsync(onEvent)`. Choose `IToolLoop` instead when you supply
the tools and want Lyntai to call them.

<!-- compile-given: string cwd; -->
```csharp
services.AddLyntai(b => b
    .AddClaudeCliProvider()
    .AddClaudeCliAgentSession()          // registers IAgentSession → ClaudeAgentSession
    .UseDefaultCandidates("claude-cli"));

var session = sp.GetRequiredService<IAgentSession>();

// Session 1 — read-only PLAN gate, streaming door (observe live tool calls):
string? resumeToken = null;
await foreach (var e in session.StreamAsync(new ClaudeAgentOptions
    { Prompt = "Plan the refactor.", ToolPolicy = AgentToolPolicy.ReadOnly, WorkingDirectory = cwd }))
{
    if (e is SessionStarted s) resumeToken = s.SessionId;
    else if (e is ToolCall tc) Console.WriteLine($"tool: {tc.Name} → {ClaudeToolCalls.FilePathOf(tc)}");
    else if (e is SessionEnded se) Console.WriteLine($"plan verdict: {se.Verdict}");
}

// Human review / approval gate here …

// Session 2 — WRITE execute gate, resumed from session 1, result door:
var result = await session.RunAsync(new ClaudeAgentOptions
    { Prompt = "Apply the refactor.", ToolPolicy = AgentToolPolicy.Write, ResumeToken = resumeToken,
      WorkingDirectory = cwd });
Console.WriteLine($"done: {result.Verdict} — {result.FinalText}");
```

**Give the agent your app's own tools, on either backend**: `AgentSessionOptions.McpServers` takes
`AgentMcpServer.Stdio(name, command, args, env)` for a tool server shipped as a child process, or
`AgentMcpServer.Http(name, url, authToken)` for one already running, and each adapter renders the list in its
own CLI's vocabulary. Naming a server makes its tools reachable, not approved — claude still needs
`ClaudeAgentOptions.AllowedTools` for a headless run, and codex gates on `--sandbox`. A server that cannot be
rendered refuses the turn (`ProviderVerdict.Unsupported`, no process spawned) rather than being dropped, and
an `AuthToken` never reaches the command line.

**The codex session** (`AddCodexCliAgentSession()`) sits behind the same `IAgentSession`, and both
`Add*CliAgentSession` extensions also register keyed by their `id` (`"claude-cli"`, `"codex-cli"` by
default). What the codex mapping cannot do (`docs/DECISIONS.md` **D35**): a tool step arrives under codex's
own item type with codex's own payload, so switch on `ToolCall.Name`; `UsageLive`, `UsageFinal.Model`
and token-level deltas are never emitted, and `SessionEnded.Subtype` is null on a turn codex ran (only a turn
refused before the spawn carries one); `DisallowedTools` is logged as unhonoured (codex
gates on `--sandbox`, from `ToolPolicy` or `CodexAgentOptions.SandboxMode`); and `SystemPrompt` travels as a
leading block of the prompt.

**A turn's stream, completed.** One `StreamAsync` call is one turn, ended by its one `SessionEnded`; the
conversation is the resume token that event carries. Two events sit beside the older usage ones. `PlanUpdated`
is the agent's WHOLE plan as it now stands (claude's `TodoWrite` list, codex's `todo_list`), each replacing the
last; a turn with none means the door sent none. `UsageReading` holds nullable counts, a unit, a scope
(`Turn` or `Cumulative`) and the time the library read it, so a count a door never sends is `null`, which
`UsageFinal`'s `0` cannot say. Counts are the door's own and are not normalised across doors, so compare a
reading only with one of the same door and scope. Both doors read `Turn` from their terminal usage line;
claude's is the turn's total over every API call, and codex's scope is taken from its usage record and has not
been re-measured across a resumed conversation. The `total_cost_usd` of a claude turn's result is a `SessionCost` before the end, a failed
turn's too; codex states no cost.

**Background work.** Claude's binary ends the work it backgrounded (a command left running, a subagent) when the turn
ends, so a `SessionEnded` does not mean that work finished. The Claude door yields `AgentTaskStarted` (the task id,
the agent's own kind word, a description, and the call that started it, which is the `ParentCallId` of a subagent's
calls), `AgentTaskUpdated` (the id and the status word the agent patched, uninterpreted: it is not an end) and
`AgentTaskEnded` (the id and the agent's status word, uninterpreted). A task still open at the result is
ended after the turn's one `SessionEnded`: read on past the terminal if you want its end, and a command the binary
killed after the turn may only ever be updated (`killed`), never ended, so a host that must close it takes its last
update. Codex and the ACP doors emit no `AgentTaskUpdated`. What to show of a task is yours.

**A subagent's words and life** (D245). A subagent's complete message yields one `TextDelta` or `Thinking` per block, each with
the `ParentCallId` of the call that spawned it (null on the session's own, which arrive as stream deltas, or whole from their message when no delta preceded it), and never a plan, a
usage tick or the session's fallback text. This door emits no child start or end event, by design (**D245**, **D253**); only a
protocol door registered with `childSessions:` yields `ChildSessionStarted` and `ChildSessionEnded` (**D346**). Here a child
**starts** at the `AgentTaskStarted` whose `Kind` is the agent's word `local_agent` (else at its first event with a parent), and
**ends** at the `AgentTaskEnded` of that task, else at the `ToolResult` of the call itself (a synchronous child opens no task). The
start states the lineage the frame did: `CallId` (the `ParentCallId` of the child's own events), `ParentTaskId`, `Depth`,
`SubagentType` and `Description`, each null where the frame states none; the end states `Status` and the same `CallId`.

**A task's output file** (`AgentTaskOutputFile`). Where a frame names the file a task's output goes to, the door yields its path once
per task, as a field of the frame: the Claude door's `output_file` (on the start if it carries one, else just before the task's end)
and a kept run's `outputFilePath` (on a spawn, progress or state frame). The Claude door also reads it, while a backgrounded command
runs, from that command's result: the sentence `Output is being written to: <path>.` in a result whose structured `tool_use_result`
names the task (`backgroundTaskId`), the one place the path is stated before the end (**D254**); a result without both yields no file.
The library reads no file: a host tails it.

**Which message said the words** (`TextDelta.MessageId`). Through the Claude door each `TextDelta` carries the `message.id` of the frame that
said it, so words can be grouped by message: a streamed delta has the id of the `message_start` before it, a whole message (a subagent's
too) its own. Null where the frame states none, and on every other door; it is never inferred.

**What the Claude door's init says it loaded, and the ends it reads** (**D252**). The `system/init` frame is also an `AgentLoaded` event
after that frame's `SessionStarted`: the `Tools`, `McpServers` (a name and the agent's own word for its state), `Skills` and `Plugins` the
agent lists, a missing list empty, and none at all when the frame carries none of the four. It is the agent's reading of itself, never the
host's request. An own assistant message whose words no stream delta carried yields them as one `TextDelta`, and a message whose words were
streamed yields none. A process that exits 0 after an assistant message with no `result` frame ends the turn `Ok` with subtype
`no-result-frame` and the last assistant text as `FinalText` (null if it had none): not a failure, unless an own tool call was never answered
(the turn stays `no-terminal-event`) or the message was an API error (it ends failed by that error). A non-zero exit is unchanged.

**Why a turn failed** (`SessionEnded.Failure`, set on every failed terminal of both CLI sessions, null on a good
one). `AgentFailure.Kind` is `Limit`, `Access`, `Transient` or `Fatal`, read from the door's OWN failure — a
rejected `rate_limit_event`, a result's `api_error_status`, a failed turn's message — and never from what the agent
said or a tool printed, so a model quoting "529 Overloaded" cannot stop its own turn. The kinds map onto the
existing verdicts and add none (`Limit` is `RateLimited`, `Access` is `AuthFailed`, `Transient` is `Failed`).
`Restriction` says what ran out (`Cause`), what it holds back (`Subject`) and how it ends (`Recovery`: a reset
moment, a retry-not-before, an owner action, or `Unknown`). Lyntai states a recovery only where the words or a
field do and never invents a deadline: a default cool-off is yours to choose. `Delivery` says whether the prompt
was read — `NeverSent` (nothing came back from the door), `Taken` (it answered) or `Uncertain` (a tool step had
begun) — which is what a retry has to know. A process fault is the harness's, not the door's: only its stderr may
name an `Access` failure, and the verdict of such a fault is still its stderr's read.

**What an agent can do** (`AgentProviderRegistry`). Both `Add*CliAgentSession` extensions also register an
`IAgentProvider` under the same `id`, and `AddLyntai` registers the `AgentProviderRegistry` that resolves one by id;
an unknown id throws `KeyNotFoundException` naming the ids that exist. `Describe()` returns an
`AgentProviderDescriptor`: its doors (`Id`, `Kind`) and, per door, one claim for EACH ability in `AgentAbilities.All`
(resume, read-only gate, MCP servers, disallowed tools, system prompt, model, steering, plan events, live usage, typed
failures, accounts, usage reading, permission requests, permission mode, effort, plugins, environment, and the six of a kept run: kept run,
queued words, keeping stop, model re-ask, replay told, repeatable open, and, after them, sign-in and child sessions). A claim is `Supported`, `Unsupported` or `Unknown`, with a `Source` (`Declared`, `Negotiated`,
`Measured`) and its `Evidence`; an ability nobody measured is `Unknown`, which a host reads as not promised, never
as not possible. Ask the descriptor rather than branching on an id. `Open(doorId)` returns the door's session, and
that session refuses an option its door states `Unsupported` before anything is spawned — one `SessionEnded` with
`ProviderVerdict.Unsupported`, subtype `option-unsupported` and `NeverSent` — where the keyed `IAgentSession` keeps
its own handling (codex's logs `DisallowedTools` and spawns). An `Unknown` ability is not refused: the option reaches
the door. Another agent is one `IAgentProvider` registered with `AddAgentProvider`; build it with `AgentProvider`
over a descriptor and a session per door and the refusal comes with it. Today's claims on the two CLI doors are
declared from the adapters, except codex's resume, which was measured; codex's plan events are `Unknown`.

**Running a turn under an account** (`AgentSessionOptions.Account`). An `AgentAccount` is a `Provider` (the id the
agent is registered under, `"claude-cli"` by default), a `Name` of your choosing and a `Home`: a configuration
directory you already set up and signed in. The door starts its child with the home in its agent's own variable, for
that turn only and over the same variable in the session's `environment`: `CLAUDE_CONFIG_DIR` for claude and
`CODEX_HOME` for codex (`Describe().Accounts.HomeVariable` names it). Lyntai creates no profile, signs in to none and
stores no credential (**D20**): it never opens the home, and the home is a path and no secret. Pass the home
absolute and existing, since the agent creates a missing one signed out and resolves a relative one against the
turn's working directory. A turn through `Open(doorId)` is refused, with no process spawned, when the account belongs
to another provider (subtype `account-other-provider`), when the door states `accounts` `Unsupported`
(`option-unsupported`), or when the name is blank, the home is blank or holds a control character, or an entry is
not one the provider reads (`account-invalid`, which the door's own session raises too); each is one `SessionEnded` with
`ProviderVerdict.Unsupported` and `NeverSent`. The keyed `IAgentSession` checks only the account's own shape, not whose
it is, so go through the provider when the account may be the wrong one.

**A permission mode, an effort and plugin folders** (`PermissionMode`, `Effort`, `PluginDirectories`, **D244**). Each is
the agent's own word, passed through and never interpreted, with an ability a door states. The claude door carries
`--permission-mode` for the words its `--help` lists (`acceptEdits`, `auto`, `bypassPermissions`, `manual`, `dontAsk`,
`plan`; 2.1.319) and `default`, which that version accepts without listing, `--effort` for `low`, `medium`, `high`, `xhigh` and `max`, and one `--plugin-dir` per fully qualified
folder (a repeat dropped, the contents never read); any other word, a relative folder, or a mode beside `SkipAllPermissions`
ends the turn before a spawn with `option-unsupported` and names what the door carries. **A named mode is your own gate:**
the turn's `ToolPolicy` mapping (`acceptEdits`) and its read-only write-tool denial are not applied beside it, while
`DisallowedTools` and the tools a headless turn always denies stand. **The codex door carries a mode and an effort** (**D341**): a mode is a sandbox word, `read-only`, `workspace-write` or `danger-full-access`, sent as `--sandbox` ahead of the tool policy's mapping (and refused beside a `CodexAgentOptions.SandboxMode` that names another), and an effort is `minimal`, `low`, `medium`, `high` or `xhigh`, sent as `-c model_reasoning_effort`; any other word, an approval word included (`exec` asks no one), ends the turn before a spawn. The levels are declared from the maker's reference and were not run here. The codex door states plugins and the HTTP door all three
`Unsupported` and refuse a turn that names one; the protocol door states a mode and an effort `Unknown`, `Negotiated` (a mode is
set through the config option of category `mode` where that offers the word, else through `session/set_mode` with an id the
agent's `modes` offer; an effort through the option of category `thought_level`, after the mode and the model; and an agent
that refuses either, or offers none, ends the turn before the prompt) and plugins `Unsupported`; `AgentPick.Apply` sets `Effort` from the pool choice's.

**A conversation another client holds** (`AgentFailure.Conflict`, **D340**). When `codex-acp` refuses a resume with `data.reason` `thread_active_writer`, the turn ends before its prompt with `Conflict` `ConversationHeld` and `Delivery` `NeverSent`. The kind stays `Fatal`, so `AddAgentRetry` never resends over a live writer and the pool holds nothing; the host decides whether to wait, ask the person or start another conversation. The words of the refusal without that field state no conflict.

**An account's sign-in** (`IAgentAuthSource`, **D342**). A provider a CLI door registers is also an `IAgentAuthSource`, found by type test as `IAgentUsageSource` is, and its door states `sign-in`. `StatusAsync(account)` answers whether the account's home is signed in and as whom, with the program's own status command, and `LoginAsync(account, request, onOutput)` starts the program's sign-in under that home and calls `onOutput` with each line as it is printed, so a device code or an address reaches your UI while the call still waits; the state it left is read afterwards. Cancelling it ends what the program started, which on Windows can include a browser the sign-in had to open (**D424**). A refused account (another provider's) or a failed program is a result, never a throw, and nothing is spawned for a refusal. The library reads no line (an address, a code or a port is the vendor's wording and where a browser runs is your deployment's) and offers no logout here. `ProviderLoginRequest.DeviceCode` asks for the program's device-code flow, for a machine with no browser: Codex runs `codex login --device-auth`, and Claude's login has no such flag and refuses it before a spawn (**D345**).

**Child agents** (`child-sessions`, **D343**, **D346**). By default every door states it `Unsupported`: a child's work shows among the session's own events with `ParentCallId` set to the call that spawned it, on the Claude CLI door and the protocol door alike, and the spawning call stays in the parent's stream. Rely on that stamp for lineage. A host that keeps a surface per child registers the protocol door with `childSessions: AcpChildSessions.ClaudeAgentAcp`: a child then arrives as `ChildSessionStarted`, its own events as `ChildSessionUpdate`s carrying its id (never the session's answer) and its end as `ChildSessionEnded`, and **the spawning call leaves the session's stream**, so a transcript that reads that call loses it.

**A turn's own variables** (`AgentSessionOptions.Environment`, **D244**). A turn can hand its child variables of its own, a null
removing one it would inherit. They sit over the registration's `environment` and beneath the account's, so a pool's account home
and keys still win, and the codex door sets its MCP bearer variables above them. The same rules as an account's `Environment` hold
for a value: it is a secret that goes into the child's environment and nowhere else, and `AgentSessionOptions.ToString()` lists the
names only. A name no environment can carry, or a value with a control character, ends the turn before a spawn
(`environment-invalid`); the HTTP door has no process and states `environment` `Unsupported`.

**An account that is a key** (AG17). `Home` may be left out, and `Environment` carries variables for that turn's child
only: an API key, a gateway's base address. Each name must be one the provider declares it reads
(`Describe().Accounts.Variables`, the home variable first; claude: `ANTHROPIC_API_KEY`, `ANTHROPIC_AUTH_TOKEN`,
`CLAUDE_CODE_OAUTH_TOKEN`, `ANTHROPIC_BASE_URL`; codex: `OPENAI_API_KEY`, `CODEX_API_KEY`; declared from the programs'
documentation, not measured), matched exactly, and the home variable is set by `Home` and never as an entry; anything else
is `account-invalid` before a spawn. An empty value is set empty, which blanks a variable the child would otherwise
read, as a gateway that takes its key in one variable asks. A value goes into the child's environment and nowhere else
(the shape of `AgentMcpServer.AuthToken`): not argv, a log line, a diagnostic or an event; `AgentAccount.ToString()`
lists the entries' names and no value; and the pool files an account by `Provider` and `Name`, so nothing is
persisted. The same account listed in two choices must carry the same entries. The value is yours to hold; a pick hands
back the account you listed, so read it from your own store when you build the pool. An ACP door states its own
list: `AddAcpAgentSession(..., accountHomeVariable: "...", accountVariables: [...])`; none declared refuses any entry.
A usage read (`AddAgentUsageReading`) of a key account is `account-refused`, since a key has no signed-in allowance.

To keep an agent from inheriting another provider's credentials, strip the names that provider declares: set each
`Variables` entry of the others to `null` in the session's `environment` (a null value removes a variable from the child).
Which to strip is your deployment's policy, and the list is the provider's fact.

**One account across an agent's doors** (`agent:`, **D234**). A CLI and an ACP adapter of one vendor are two
providers with two ids, so by default an account built for one is refused by the other. Pass the same `agent:` string
to each registration (`AddClaudeCliAgentSession(agent: "claude")`, `AddAcpAgentSession("claude-acp", …,
accountHomeVariable: "CLAUDE_CONFIG_DIR", agent: "claude")`; the string is yours and no vendor name is special) and
file the account under it (`AgentAccount.Provider = "claude"`): each door accepts it, the account's home reaches the
child in that door's variable, and an account filed under a door's own id still reaches that door alone. List the one
account in the choices of each provider and the pool holds it once: a limit, a cool-off, a clear or a probe lease on it
through one door is the other's too, as is a model held on it; an endpoint restriction stays the one provider's.
Every door of an agent must read the home through the same variable: a door that does not is refused when it is
registered, and a door that names an agent but reads no account is refused too. A host's own provider states
`AgentProviderDescriptor.Agent` and registers through `AddAgentProvider(descriptor, factory)` to be held to the same rule
at the call. A pool built over an account whose key is neither its choice's provider nor that provider's agent throws
when it is built. Holds already stored for an account filed under a provider id stay where they were; an account moved
under an agent starts without them.

**An agent that speaks the Agent Client Protocol** (`AddAcpAgentSession`). Any ACP agent (`claude-agent-acp`,
`codex-acp`, your own) is a third door: JSON-RPC 2.0 over the stdio of a process started for the turn and ended with
it. It registers keyed by `id` and as an `IAgentProvider` with one door, `"acp"`, and adds no unkeyed
`IAgentSession`, so the CLI door you resolve unkeyed does not change. It is its own provider, with its own id:
`"claude-acp"` is not `"claude-cli"`, and an `AgentAccount` names the one it belongs to, or the agent both name.

<!-- compile-given: string cwd; -->
```csharp
services.AddLyntai(b => b
    .AddAcpAgentSession("codex-acp", "codex-acp", accountHomeVariable: "CODEX_HOME"));

var door = sp.GetRequiredService<AgentProviderRegistry>().Get("codex-acp").Open("acp");
var result = await door.RunAsync(new AgentSessionOptions { Prompt = "Summarise the repository.", WorkingDirectory = cwd });
Console.WriteLine($"{result.Verdict}: {result.FinalText}");
```

**An agent with extensions of its own** is taught to the door by an `IAcpExtensionReader` passed as `extensions:`, which
reads an update's `_meta`, an error's `data`, a prompt answer's `_meta` and a notification of the agent's own and answers events or an `AgentFailure`. Naming
a set replaces the default, which is every shipped reader (`AcpExtensionReaders.Default`), so a door for one agent narrows
to that agent's keys and a third agent's reader is named beside them.

<!-- compile-given: IAcpExtensionReader myAgentReader; -->
```csharp
services.AddLyntai(b => b
    .AddAcpAgentSession("my-acp", "my-agent-acp",
        extensions: [AcpExtensionReaders.AirSessionFailure, myAgentReader]));
```

**A person who decides a tool call** is handed the agent's `session/request_permission` by an `IAcpPermissionApprover`
passed as `permissionApprover:`, and the door then states `permission-requests` `Supported` (`Unsupported` where none is
registered, when the tool policy answers). It is asked for each request of a write turn, with the agent's tool call
(its own JSON) and the options it offered, and answers `Approve` (the `allow_once` option), `Deny` (`reject_once`),
`Choose(optionId)` for one of the agent's own, or `Cancel` (the protocol's `cancelled`). **An answer covers the one call**
(**D423**): an `allow_always` or `reject_always` is reached only by naming it, and an agent that offers no option for the one call is
answered `cancelled`. The agent is answered once: when the approver answers, when the turn is cancelled
(`cancelled`), or when half of the turn's inactivity window has passed with no answer, which is a refusal and leaves
the agent the other half to act on it before the clock ends a silent process. An approver that throws, answers null or
names an option the agent did not offer refuses; a read-only turn rejects without asking, so the gate stays a promise.
**What is nobody's to answer never reaches the approver** and is `cancelled`, with or without one: a request that names another session, one
made while the session is still being opened, one after a stop, and one for a call of a turn a stop ended. The approver is called beside the
stream, so a `PermissionRequested` event marks the request's place in it: match the two by `RequestId` if you must have read what came before.

<!-- compile-given: IAcpPermissionApprover askThePerson; -->
```csharp
services.AddLyntai(b => b
    .AddAcpAgentSession("claude-acp", "claude-agent-acp", permissionApprover: askThePerson));
```

**A person who takes longer than that** is waited for when the host registers it: `permissionWait:
AcpPermissionWait.AsLongAsApproverHolds` makes a request wait as long as the approver holds it, with no refusal at half the
window, and tells the process runner not to read the wait as a silent agent (`InactivityPause`): the runner's window is
stopped while any request is held and starts again from the answer. The turn is still ended by its caller's cancellation,
which answers the request `cancelled`. It needs an approver and a runner that says it can be told
(`IProcessRunner.CanPauseInactivity`; the shipped `ProcessRunner` can), and a session whose runner cannot be told is
refused when it is first built from the container. The default stays half the window, so an approver registered and forgotten
never hangs a turn.

<!-- compile-given: IAcpPermissionApprover askThePerson; -->
```csharp
services.AddLyntai(b => b
    .AddAcpAgentSession("claude-acp", "claude-agent-acp",
        permissionApprover: askThePerson, permissionWait: AcpPermissionWait.AsLongAsApproverHolds));
```

**A run kept across turns** is an optional second door onto the same agent: register it with `keptRun: AcpKeptRun.ClaudeAgentAcp`
(`claude-agent-acp`, the one agent whose record shows it; any other agent states the abilities `Unknown`) and the provider is also an
`IAgentRunProvider`, found by type test on what the registry returns. `OpenRunAsync` spawns the agent once and opens its session
once; each `SendAsync` is a turn of it, the one-turn stream with exactly one `SessionEnded`, the open's `AgentOffers` and
`SessionStarted` leading the first. `AgentSessionOptions.Prompt` is read as nothing there, `SystemPrompt` leads the first prompt only,
and an `Account` is the run's for its life. **A word** is a `SendAsync` on a busy run, taken where the door states `queued-words`
`Supported`: the agent queues it and folds it into the running turn at its next step, so the earlier turn ends `Ok` with subtype
`folded` and every usage count 0, and the later turn owns the rest (the CLI door's word may be the next turn instead, below); the run never sends `session/cancel` with a word on its way
(`StopAsync` then sends nothing and returns false: stop again once the earlier turn has ended). **A refusal is a turn, never a
throw**: `SendAsync` is refused with an `Unsupported` `SessionEnded` (`NeverSent`) of subtype `run-busy` where the door takes no
word, and `run-request-held` while a permission request is held, since no record shows a word beside one. A run whose open failed, or that was refused
before a spawn (an option the door cannot honour, a blank resume token, a runner that cannot pause its window), is already over: its
`Ended` holds the typed failure, and the host opens another run, since the library never repeats an open. `StopAsync` sends
`session/cancel` as the one-turn door does. Wait for the cancelled turn's `Ended` before sending the next prompt.
The `keeping-stop` ability records this for `claude-agent-acp` 0.109.1. The guide above shows the alternative of opening
another process with the conversation id. A stop while another word is on its way remains a separate case.
`DisposeAsync` closes stdin and ends the process; every caller of it returns once the run is over,
which is after two graces at most (5 s for the agent to leave, 5 s for its kill to end it, and `Ended`'s `Diagnostic` says when it did
not), so a host that closes several runs disposes them at once, not one after another. An agent that leaves within its grace has ended by
itself, so a process it had detached goes on; one that has to be killed takes everything it started with it (on Windows, **D424**). The process's inactivity window counts only while
a sent turn runs, so the runner must be able to pause it (`IProcessRunner.CanPauseInactivity`; the shipped one can).

**A run whose runner, approver or tools are its own** needs no container and no registration: build a session for it and open the run from
that. The door's refusals are the same; the account's provider is yours to check, and a word on a busy run is refused.

<!-- compile-given: IProcessRunner processes; IAcpPermissionApprover askThePerson; byte[] png; -->
```csharp
var session = new AcpAgentSession(processes, new LyntaiOptions(), "claude-agent-acp",
    permissionApprover: askThePerson, permissionWait: AcpPermissionWait.AsLongAsApproverHolds,
    cancelGrace: Timeout.InfiniteTimeSpan);   // you bound a stop, by disposing the run; the dispose stays bounded
await using var run = await session.OpenRunAsync(new AgentSessionOptions
{
    Prompt = "", WorkingDirectory = "/work", ToolPolicy = AgentToolPolicy.Write, PermissionMode = "default", Model = "sonnet",
    McpServers = [AgentMcpServer.Http("notes", "https://example.com/mcp") with { Headers = new Dictionary<string, string> { ["X-Room"] = "blue" } }],
});
var prompt = new AgentPrompt("what is wrong here?") { Images = run.TakesImages ? [new TextAttachment("image/png", png)] : [] };
var turn = await run.SendAsync(prompt);
await foreach (var evt in turn.Events)
{
    if (evt is AgentSettingsChanged { Now: var now }) Console.WriteLine($"now in {now.CurrentModeId}");
    if (evt is SessionCost cost) Console.WriteLine($"{cost.Amount} {cost.Currency} so far");
}
```

An image needs the agent's `promptCapabilities.image` (`run.TakesImages`), is inline and is sent after the words; one that cannot be sent refuses
the prompt (`run-images-unavailable`), since an agent would otherwise answer about something it never saw. A runner whose children live elsewhere
overrides `IProcessRunner.ResolveWorkingDirectory`: what it answers is both the session's `cwd` and the spawn's directory, so
`/home/me` in a Linux subsystem is not read as a Windows path. `sessionMeta:` is sent as the open's `_meta`, as given.

**Background work and the turn it wakes**: a run declares AIR's `asyncTasks` at `initialize`, so the frames for work the agent
backgrounds are `AgentTaskStarted` and `AgentTaskEnded` events (a task the agent stopped and then saw complete is reported ended
twice, and the last is its ending; an `AgentTaskOutputFile` names the file its output goes to). An agent whose background work ended may speak again with no prompt out: that is a woken
turn, an `AgentRunTurn` on `run.WokenTurns`, whose events lead with the task endings that were seen while nothing ran. It ends
only when you say so, by `AgentRunOptions.WokenTurnQuiet` passed to `OpenRunAsync` (silence, while it has no call open and no
request held, ends it with subtype `quiet`); with none set the library never ends one, and `SendAsync` is refused, `run-woken-turn`,
while one runs, since a prompt sent into it is never answered.

**A steer** cuts into the running turn at once, where a word waits for the agent's next step: the run is an `IAgentRunSteering`,
found by type test, and the door states `steering` `Supported` (**D347**). `SteerAsync(words)` answers where the words went:
`Injected` (the step in flight is cut, the turn goes on to its one end, and a call it had announced may never be finished),
`PromptRequired` (no turn ran, and the door asks the agent to leave the words to you: send them with `SendAsync`) or
`StartedNewTurn` (an agent that began a turn with them anyway: it is a woken turn on `WokenTurns`). It is refused, as a result and
never a throw, where the agent's open did not state `_meta.steering.supported` (`run-steering-unavailable`), while a request is held,
while a woken turn runs or a stop is out, and a stop is not sent while a steer waits for its answer. `Failed` means the landing is
not known: an error, an outcome the door has no reading for, or the run's end first.

**What an agent adds beside the protocol** (**D426**) is carried and never interpreted: which agent has a method and what it means are
yours. The run is an `IAcpAgentRun`, found by type test, and `InitializeResult` and `OpenResult` are the agent's own answers, whole, to
decide by. Two things cross it:

- **A notification** that is not `session/update` goes to your reader's `ReadNotification`, and what that returns is told once, in the order the
  agent wrote it: among the running turn's events, or on `run.BetweenTurns` while none runs, the open included. A host that waits for a
  tool server before its first prompt reads it there. One that no reader knows is counted in `SessionEnded.Unread`.
- **A request** is `run.RequestAsync(new AcpExtensionRequest(method, parameters))`, in a turn or between two, for a method that begins with `_`.
  The reply is the task's result and, the same object, an event in its place, so an answer the agent wrote before the turn's end is
  read before it. An error the agent answers is `Error` (`-32601`: it has no such method).

```csharp
using System.Text.Json;

sealed class AcmeReader : IAcpExtensionReader
{
    public AcpUpdateReading? ReadNotification(string method, JsonElement parameters, TimeProvider time) =>
        method.StartsWith("_acme.dev/", StringComparison.Ordinal)
            ? new([new AcpExtensionNotification(method, parameters)]) { KeepsFailure = true }   // passed on whole; it says nothing of a failure
            : null;
}
```

<!-- compile-given: IProcessRunner processes; IAcpExtensionReader acmeReader; -->
```csharp
using System.Text.Json.Nodes;

var session = new AcpAgentSession(processes, new LyntaiOptions(), "acme-agent", extensions: [acmeReader]);
await using var run = (IAcpAgentRun)await session.OpenRunAsync(new AgentSessionOptions { Prompt = "", WorkingDirectory = "/work" });
await foreach (var evt in (await run.SendAsync("go")).Events)
{
    if (evt is AcpExtensionNotification { Method: "_acme.dev/answered" })
        _ = run.RequestAsync(new("_acme.dev/session/info", new JsonObject { ["sessionId"] = run.SessionId }));
    if (evt is AcpExtensionReply { Result: { } info }) Console.WriteLine($"{info.GetProperty("used")} tokens in the session");
}
```

A request is the run's and not the turn's: `StopAsync` leaves it waiting, cancelling its token ends that wait alone and drops a late
answer, and the run's end answers it `Unanswered` with the reason. No clock is armed, so bound the wait with the token. The door answers the agent's own
requests as before (`method not found`), and a one-turn session reads notifications but sends no request.

<!-- compile-given: IAgentRunProvider runs; -->
```csharp
await using var run = await runs.OpenRunAsync("acp", new AgentSessionOptions { Prompt = "", WorkingDirectory = "/work" });
var turn = await run.SendAsync("read the failing test");
await foreach (var evt in turn.Events)
{
    if (evt is TextDelta words) Console.Write(words.Text);
}

var next = await run.SendAsync("now fix it");   // the same process and conversation
```

**The `claude` CLI door keeps a run too**: `AddClaudeCliAgentSession`'s provider is also an `IAgentRunProvider`, opening one
`-p --input-format stream-json` process with stdin held open, a user line per turn, each turn ended by its own `result`. The open is
the spawn, so `SessionId` is null until the CLI's first `system/init`, which comes with the first turn; `SystemPrompt` rides the
launch and holds for every turn, and the `McpServers` document lives as long as the run. `StopAsync` writes the CLI's interrupt
request: the turn ends failed, subtype `cancelled`, a line is refused `run-busy` until that turn has ended and the interrupt is
answered, and an interrupt unanswered for 5 s ends the run. **A word on a busy run is taken** (`queued-words` `Supported`, recorded on
claude 2.1.325) and lands where the CLI's step puts it, which the run reads from the CLI's own echo of the line
(`--replay-user-messages`) and the earlier turn's end tells you: `folded` when the word went into the running turn (a tool step), with
no final usage of its own since the one `result` is the word's; its own ordinary end when the CLI finished first (a streaming step),
and the word is then the next turn. You learn it when the CLI takes the word up, not when you send it. Send as many as you like: one
line at a time is out unechoed and the rest wait in the run, `StopAsync` sends nothing until they have landed, and a run that ends
first ends each of them failed, `NeverSent` where no echo came. There is no steer
and no woken turn: `WokenTurns` completes empty, and while the CLI speaks with no turn of yours running a line is refused
`run-woken-turn` until its `result`, read as unread frames on your next turn. A kept run's launch now needs a `claude` that knows
`--replay-user-messages`; the record is 2.1.325, and one that refuses the flag ends the run at its start rather than run without it.

<!-- compile-given: IAgentRun run; AgentDoor door; -->
```csharp
var fix = await run.SendAsync("fix the failing test");
if (door.SupportFor(AgentAbilities.QueuedWords) == AgentSupport.Supported)
{
    var word = await run.SendAsync("and leave the snapshot alone");   // sent while the first turn runs
    var landed = (await fix.Ended).Subtype == AgentRunSubtypes.Folded
        ? "went into the running turn, and the word's turn holds the answer to both"
        : "is a turn of its own, after the first one's end";
    Console.WriteLine($"The word {landed}: {(await word.Ended).FinalText}");
}
```

A turn is `initialize`, then `session/new`, or for a `ResumeToken` `session/resume` where the agent's `initialize`
answer states `sessionCapabilities.resume` and `session/load` where it states `loadSession`, then `session/prompt`.
An agent that states neither refuses the turn before the prompt (`option-unsupported`, `NeverSent`), which is why
the door states `resume` as `Unknown` with the source `Negotiated`: only the agent can say. A load's replay of the
conversation is dropped. **A `PermissionMode`, a `Model` and an `Effort`** are set between the two, in that order (**D423**): a mode may bring a
model of its own and a model decides which efforts there are, so each is asked and judged by what the agent says at that point. A mode is set through
the agent's config option of category `mode` where that offers it, else through `session/set_mode`. What the sets moved is an
`AgentSettingsChanged` before `SessionStarted`. The door reads the agent's model option from its answer by its `category` (an option of another
category is never taken for its id; one that states none is known by the usual id), sends `session/set_config_option` and prompts only when the agent took it. An agent that states no model option, one that
answers the set with an error, and one that answers another model from its own list end the turn the same way as an
unsupported `resume` (`option-unsupported`, `NeverSent`, no `SessionStarted`), with the agent's words and the models it
offers in the diagnostic; an id the list does not name is the agent's to accept, so the list does not judge it, unless the registration
says `listedModelsOnly: true`, which refuses one before anything is set. The
door states `model` as `Unknown`, `Negotiated` for the same reason. The mapping is the protocol's own words and nothing inferred: `agent_message_chunk` is
`TextDelta`, `agent_thought_chunk` `Thinking`, `plan` `PlanUpdated`, `tool_call` a `ToolCall` and a finished
`tool_call_update` a `ToolResult` (the name is the protocol's `kind`, the payload the update's own object, so read
`title` and `rawInput` from it). `claude-agent-acp` opens a call before it has written the arguments (`rawInput: {}`) and sends
them in later updates, so such a call is one `ToolCall` still, yielded when they are whole: at the call's own progress or the
permission request that names it, at the next `usage_update` or call beside it, or at the turn's end. A long argument (a file being
written) so shows its call when it is written and not when it is begun. The prompt's `usage` is a `UsageFinal` and a `UsageReading`. A count the agent
does not send is `null` on the reading; counts are the agent's own (`codex-acp`'s input excludes what it read from a
cache). The open's answer is an `AgentOffers` event before any set or the prompt (the config options with category, id, current value and values, the modes, each list cut to 25), yielded on a refused turn too and never counted toward delivery. `usage_update` carries the context window, not counts, so no `UsageLive` is emitted: it is a `ContextReading` (`UsedTokens`,
`WindowTokens`), each figure null when the agent did not send it, and a `SessionCost` where it states one: the agent's own figure for the
session so far, each replacing the last, which the library neither prices nor adds up. A mode, model or option the agent changes by itself is an
`AgentSettingsChanged` holding every setting as it now stands. The library acts on none of it: a host that promised a mode disposes the run when it is
left. On a kept run a change between turns is on `run.Offers` at once and leads the next turn's events. A line on the agent's stdout that is no
message is an `UnreadLine`.

A failure is read from the agent's own fields, never its prose: the JSON-RPC error's code (`-32000` is access) and
`data` — `errorKind` from `claude-agent-acp` (the same categories the claude door reads), `codexErrorInfo` with the
sentence in `data.message` from `codex-acp` — a rejected rate-limit frame `claude-agent-acp` forwards, and the
`sessionFailure` field the door declares at `initialize`, which is how `codex-acp` says a failure it ends with
`end_turn`. A sentence only fills a detail the fields left open, such as when a limit resets, or is read where no field said
anything; an error whose words are the model's own long answer, which `claude-agent-acp` sends on some turns, is never read as one. A stop reason of
`refusal`, `max_tokens`, `max_turn_requests` or `cancelled` unrequested is a fatal failure. An agent that fails a turn
with `end_turn` and no field reads as a clean end, because nothing on its wire says otherwise.

`session/request_permission` follows `ToolPolicy`: read-only rejects every request, write allows each once and never
for good, and an agent in a mode that asks for nothing is gated by its mode. A write turn's requests go to a person
instead where the registration passes a `permissionApprover:` (above); a read-only turn never asks it. The door
offers no filesystem and no
terminal, and answers any other request `method not found`. `DisallowedTools` is `Unsupported`, and so is steering
unless the registration keeps a run (`keptRun:`, above);
`SystemPrompt` is a leading text block; plan events are `Unknown` until a real agent's plan is recorded. Cancelling
the token sends `session/cancel` and waits for the agent's answer for `AcpAgentSession.DefaultCancelGrace` (5 s)
before killing the process, and the cancellation then propagates (`cancelGrace:` sets another). `accountHomeVariable` is `CLAUDE_CONFIG_DIR` for
`claude-agent-acp` and `CODEX_HOME` for `codex-acp`, which exits at startup when its home does not exist; left null
the door states `accounts` `Unsupported`. A BYO `IProcessRunner` must implement `ExchangeLinesAsync`, the live-stdin
member the shipped runner has, or the turn is refused (`runner-unsupported`) before it spawns. The tests run against a stand-in
(`devtools/scripts/acp-stub.mjs`) at zero tokens; set `LYNTAI_LIVE_ACP=1` with an agent installed to run the two live
tests, which use an empty home with every credential variable removed and so cannot sign in or spend a token. To check the reader
against what agents really sent, point `LYNTAI_ACP_RECORDS` at a folder of your own logs (`<run>/log.jsonl`, one
`{"at","dir","msg"}` a line) and run `AcpRecordReplayTests`: it replays each through both doors' reader, starts nothing and prints counts.

**Replacing an agent driver you already run.** Your process layer can stay: register your own `IProcessRunner` before `AddLyntai`, and an
`IAgentRun` starts its agent through it (it needs the live-stdin member and a window that can be paused, as above). A run that opens and
answers is not yet a replacement. Play the same sessions through the old driver and the new one, and compare both what is sent to the agent
and what your application receives:

- **Options and modes.** An agent may state its modes as `modes`, as a config option, or both, so compare the whole `AgentOffers` (`Options`
  as well as `Modes`). This door sets the mode, the model and the effort, and no other option. After a `session/set_mode` that the agent answers
  without its options it sets the model and the effort even where they looked right, so an old driver may send a line less.
- **Images.** Look for the image in the `session/prompt` that was sent, not in your own request. A kept run carries them; a one-turn
  `AgentSessionOptions` has no image field.
- **What the vendor adds.** Its notifications reach your reader, and `IAcpAgentRun.RequestAsync` asks its own methods (above). A request it makes of you
  outside the protocol is answered `method not found`, so keep your driver for an agent whose use rests on one.
- **A stop while a permission request is held.** The request is answered `cancelled`, the turn ends once, and a late approval does nothing.
- **Tools.** The same servers reach the agent with the same arguments and environment, and a call to one of them succeeds.
- **Usage.** Compare the counts of a real turn, not of a stand-in: what each count includes, and which ones the agent never sends.

Differences in wording can usually be accepted. Decide each difference in behaviour by name, and keep the old driver for what you cannot accept.

**A chat-completions endpoint as an agent** (`AddHttpAgentSession`, **D233**). A model reached over HTTP is one more
provider when Lyntai's own `ToolLoop` is its executor: the registered tools, guards, selector and `IToolApprover`s run
the turn, and the door is `"http"` (kind `AgentDoorKinds.Http`), keyed by `id` and an `IAgentProvider`, with no unkeyed
session. It speaks the OpenAI-shaped wire at the URL it is given (an Ollama server at its `/v1`) and has **one pinned
route**: nothing falls over to another endpoint, so a retry is `AddAgentRetry`'s alone.

<!-- compile-given: string key; -->
```csharp
services.AddLyntai(b => b
    .AddHttpAgentSession("openrouter-agent", o =>
    {
        o.BaseUrl = "https://openrouter.ai/api/v1";
        o.ApiKey = key;
        o.Model = "vendor/model";
    }));

var door = sp.GetRequiredService<AgentProviderRegistry>().Get("openrouter-agent").Open("http");
var result = await door.RunAsync(new AgentSessionOptions { Prompt = "Summarise the open tasks.", ToolPolicy = AgentToolPolicy.Write });
Console.WriteLine($"{result.Verdict}: {result.FinalText}");
```

A turn's events are the loop's, at turn granularity: assistant text, a `ToolCall` and a `ToolResult` per round trip, a
`UsageFinal` and one `SessionEnded`, with no `SessionStarted` since the loop has no session id. **A read-only turn is
offered no tool**; a write turn is offered the registered ones less `DisallowedTools`. The door states `resume`,
`mcp-servers`, `steering`, `plan-events`, `live-usage`, `accounts` and `usage-reading` `Unsupported` (the key is the
registration's own), `model` `Unknown` (the id is the request's `model` field, and whether the endpoint runs it is the
endpoint's: a single-model `llama-server` answers with the one it loaded), and every option it cannot honour is refused
before any call. **The turn's prompt, system prompt and each tool's result go to the endpoint, which may be a remote
service**; which repositories that may include is yours to admit. A failed turn's `Failure` is read from the response's
own status, `Retry-After` and error envelope (`ProviderVerdictClassifier.ReadHttpFailure`), a transport fault being
`Transient`. Each request goes out once: an empty or malformed body is the turn's failure, where `AddHttpProvider`'s
provider sends the request once more, so the retry below is the only one the door has. `Delivery` is `NeverSent` only when the connection never opened, `Taken` once any response arrived,
`Uncertain` once a tool ran and for a request that may have left without an answer. Cancelling the token propagates
as on the other doors, never as a failure. Like every session it is not bound by the front door: no cap, limiter,
cache or refusal screen applies.

**Retrying a transient failure** (`AddAgentRetry`, off unless you call it). Every registered `IAgentSession` —
unkeyed and keyed, whichever order you register them in — is wrapped in a `RetryingAgentSession` when `AddLyntai`
finishes composing. It acts on `Failure.Kind == Transient` and nothing else, at most `MaxRetries` times (default
2), waiting `InitialDelay` doubled per retry up to `MaxDelay` — or a stated retry-not-before moment, if that is
later and within `MaxDelay`. The wait runs on the container's `TimeProvider` and a cancellation cuts it. What it
sends depends on `Delivery`: `NeverSent` sends the same prompt again; `Taken` resumes the conversation from the
failed attempt's session id with `ContinueWord` (default `"continue"`), marked `AgentSessionOptions.ContinuesTurn` so the
Codex exec and protocol doors do not send again the system prompt the conversation holds (the Claude door's
`--append-system-prompt` lasts one process, so it still carries it), and with no session to resume does not
retry, since resending would send the prompt twice; `Uncertain` is never retried, as a tool step may have acted. Wrapping keeps
who disposes a session: one registered by factory or type is disposed with the provider or scope that built it, and an instance
stays yours.
Events are forwarded live, so a retried turn's stream holds the failed attempt's events and then the next
attempt's, and only a failed terminal that is about to be retried is withheld: you see one `SessionEnded`, the
last attempt's, and a transient failure that was not retried says why in its `Diagnostic`. One layer owns the
budget: wrapping a `RetryingAgentSession` in another, or registering one by hand beside `AddAgentRetry`, throws.

**Carrying work to another agent** is [a section of its own](#go-on-where-another-agent-or-process-left-off): `SessionContextLog.Open`
gives any provider here a session over one record of the work. Its parts can be used alone (**D429**):

- **`SessionContext`** is the record as a value: typed entries, each with an id a later one may replace, who wrote it and where it is from.
- **`AgentHandover.Decide(context, descriptor, doorId, account)`** says whether a conversation goes on: only on the same provider, door and
  account as the newest turn, and only where the door states `resume` `Supported`. Otherwise its `Reason` is `ProviderChanged`, `DoorChanged`,
  `AccountChanged`, `ResumeUnsupported`, `ResumeNotMeasured`, `NoSuchDoor` or `NoConversation`. When to hand over stays yours.
- **`IContextRendering`** puts the record into words: `Resume` for a conversation that goes on, `Prompt` for a new one, and `Seed`, which writes it as
  the agent's own resumable conversation where a provider has a writer. None ships yet, and `Open` never picks it.
- **`SessionContextLog.RecordAsync`** keeps a turn that something else drives, and `SettleAsync` asks your tools about the steps that were cut off.

**Running turns across several accounts** (an account pool; `AddAgentAccountPool`, off unless you call it). List your
`AgentChoice`s in the order you prefer them — a provider, optionally a model and an effort word, and the accounts to
try for it — and the pool answers which account the next turn runs on, walking a choice's accounts before the next
choice. **Ask once per turn**, run the turn on the pick, and give the pick back with the turn's terminal event; a
rotation therefore lands on the next pick, never inside a turn:

<!-- compile-given: AgentAccountPool pool; IAgentSession session; AgentSessionOptions turn; -->
```csharp
var asked = await pool.PickAsync();
if (asked.Pick is { } pick)
{
    SessionEnded? ended = null;
    await foreach (var e in session.StreamAsync(pick.Apply(turn)))
        if (e is SessionEnded end) ended = end;

    await pool.ReportAsync(pick, ended!);          // a failure's restriction is held; a success clears the attempt's
}
else
{
    // every seat is restricted: asked.ReadyAt is the earliest moment time alone could free one (null = only you can)
}
```

`pick.Apply(options)` sets the options' `Account` and, when the choice names them, the `Model` and the `Effort` (the
host's own stand otherwise); a door that does not carry the effort refuses the turn. The pool never sleeps and never
decides to wait.

**What a failure holds.** The door's own `Restriction` (never the agent's words) is held on what it covers, and a seat
runs only if EVERY restriction covering it permits: `Account` holds the account, `Endpoint` the provider (all its
accounts), `Model` and an unstated subject the account and model that met it. `Pool` holds the allowance an
`IAgentAllowanceSource` showed several accounts share — a door implements it beside `IAgentProvider` and gives its
evidence. **No shipped door does**, since neither vendor's answer says which accounts share one, so today it holds only the
account it was seen on: another profile name proves nothing. A limit or an
access failure holds something even when the door stated nothing more; a transient or fatal failure only when it
carries a restriction. Two limits on one account are two holds, with their own moments.

**A hold ends, and then proves nothing.** A stated reset or retry-not-before moment passing releases the hold; so does
`ClearAsync(id, revision)`. A released hold permits ONE attempt at a time, leased for `AttemptLease` (default 30
minutes, which should outlast your longest turn) — a second ask is turned to the next seat. That attempt's success
removes the hold; its failure restates it at the next revision, so a clear you made from an older reading cannot lift
it (`ClearAsync` returns false). An **owner action** (an empty balance, a signed-out account) never expires: only your
clear releases it. A recovery the door did not state holds until you clear it, because Lyntai invents no deadline;
set `UnknownProbeAfter` to let a probe through after a cool-off of your choosing — a bare 429 reads this way, and
without it holds its seat until you act. `HoldsAsync()` lists every hold with its id, revision, state and the moment
time alone releases it.

`ReportReadingAsync(account, measuredAt, hasRoom)` takes a reading of an account's allowance, the input an
`IAgentUsageSource` read can feed (below), though nothing connects the two for you. It lifts a hold with a stated reset moment only when the reading shows room and was measured after
the hold was taken; an older reading, one that shows nothing (`null`: absent is unknown, never zero), an owner
action, an unknown recovery and a service's own retry-not-before (a `Retry-After`) are left alone. Which permitted seat serves beyond the first is an `IAgentAccountPolicy`
you register yourself; only the ordered walk ships.

Holds are written through the registered `IKeyValueStore`, one key per hold under `lyntai:agent-pool:<name>:hold:`
(`AgentPoolOptions.Name`), and read back on first use, so a restart keeps them and an attempt that was in flight when
the process died bars the seat until its lease runs out; with no store the pool is process-only. **Two processes
sharing one pool are not supported**: the store has no compare-and-set, so each would hold its own picture and the
last writer would win. Give each process its own pool name, or one owner.

**Reading an account's whole allowance** (`IAgentUsageSource`; `AddAgentUsageReading`, off unless you call it). A turn
reports its own usage; what an account has left across every surface is only the vendor's own server's to say, so
this asks it. Find it by type test on the provider and call it yourself — **nothing in the library ever does**, not a
turn, a retry, a pick or `ReportReadingAsync`, because each read starts the vendor's binary under the account's home:

<!-- compile-given: AgentAccount account; AgentAccountPool pool; -->
```csharp
// services.AddLyntai(b => b.AddClaudeCliAgentSession().AddAgentUsageReading(o => o.Timeout = TimeSpan.FromSeconds(45)));
if (sp.GetRequiredService<AgentProviderRegistry>().Get("claude-cli") is IAgentUsageSource usage)
{
    var reading = await usage.ReadAllowanceAsync(account);
    if (reading.IsKnown)
        foreach (var w in reading.Windows) Console.WriteLine($"{w.Name}: {w.UsedPercent}% used, resets {w.ResetsAt}");
    else Console.WriteLine($"unknown: {reading.UnknownReason}");

    await pool.ReportReadingAsync(account, reading.MeasuredAt, reading.HasRoom);   // yours to wire; the pool never asks
}
```

Without `AddAgentUsageReading` (or with `o.Enabled = false`) a read answers `disabled` and starts nothing. When on, a
read asks the binary its version first (of no account's home) and **starts the server only for a version whose
signed-in usage response is validated** — claude 2.1.296 and codex-cli 0.160.0, which the descriptor's
`usage-reading` claim names in `AppliesTo`; any other version reads `version-not-validated`, and one whose
version cannot be read reads `version-unreadable`. The server is claude's `-p --input-format stream-json` with a `get_usage` control request, or
codex's `app-server` with `account/rateLimits/read`; neither spends model usage. Each request is written only once the
answer to the one before it has arrived, and an error answer to the first ends the read as unknown. It runs under the account's home,
in a fresh empty working directory (so no project's extensions load), bounded by `AgentUsageReadingOptions.Timeout`
(default 30 seconds); the process tree is ended when the answer arrives, the time passes, the server ends, or the
token is cancelled, which rethrows. It needs a runner that can hold a process open (`IProcessRunner.ExchangeLinesAsync`, the live-stdin member;
the shipped one does, a runner of your own that does not reads `runner-unsupported`).

**A version you chose.** A host that keeps an agent at a version of its own sets `AgentUsageReadingOptions.VersionPolicy`:
`AgentUsageVersionPolicies.AnyVersion` starts the server on whatever is installed with no version probe, and an
`IAgentUsageVersionPolicy` of yours says whether the binary is probed (`ProbesVersion`) and whether the server starts
(`ShouldStart`), given the provider, the account, the version read and whether the library validated it. The default is
`ValidatedOnly`. **The claim does not move**: the descriptor names the same validated versions under every policy, and an
answer this reader does not recognise is `unrecognised-answer` whichever policy let the server start, so a wider policy
risks only a read that is unknown. The reading names the `Version` it was read on and `VersionValidated`, so a reading taken
under your policy is told from a validated one (`VersionValidated` false); under `AnyVersion` both are null. A policy that
throws reads `version-not-validated`, and a version that cannot be read reads `version-unreadable` without asking it.

**Where the server runs, and what it is told.** **The folder is a project to the vendor**: it keys state by that path and
loads the project's extensions from it. `AgentUsageReadingOptions.WorkingDirectory` is a function of the account that
returns a fully qualified path, or null for the fresh folder above (removed when the read ends). A named folder is
created when absent and **never removed or emptied** — it is yours, so name one only where the vendor keeping state
there, or loading what it holds, is meant. A path that is not fully qualified, holds a control character, or comes from a
function that throws reads `account-refused` before anything starts, the version probe included. `ClientName` and
`ClientVersion` (default `lyntai` and `1`; 1 to 64 characters, no control character, refused where
`AddAgentUsageReading` sets them) are what codex's `initialize` tells the server its client is, since a server may act on
it; claude's control request carries no client, so both are ignored there.

**What a start may do is declared, not hidden.** The `usage-reading` claim's `SideEffects` lists `RefreshesCredentials`,
`ChangesConfiguration`, `LoadsExtensions`, `OpensListener` and `LeavesProcess` as things the vendor's start MAY do,
since none can be ruled out from outside. Seen on a start under an empty home: claude wrote `.claude.json`, `backups`,
`plugins` and `sessions` into it; codex created its state databases and a skills folder and made a network request.
Whether a read disturbs a turn running on the same home was not measured, so read an account between its turns.

**The reading** (`AgentAllowanceReading`) holds the windows the server stated (`AgentAllowanceWindow`: `five-hour`,
`weekly`, or `<n>-minutes` for another length, each with `UsedPercent`, `Length` and `ResetsAt` where stated), the
`Plan` the server named and `MeasuredAt`, on the library's clock. `UsedPercent` is kept as the server wrote it
(`23.5` is 23.5), with a `UsedStep` of the least difference its digits show (1 for `23`, 0.1 for `23.5`, null in exponent
form); a window stating a use or a reset is kept with the other null, and one stating neither is left out. A window with a
`Scope` is not the account's own limit — Claude's `seven_day_<scope>` weeks, a Codex limit other than the own one from
`rateLimitsByLimitId` — and `Limits` holds Claude's `limits[]` rows by kind and scope, `LimitId` Codex's name for the own
limit. The reading does not carry the account id, the credits or any severity. **Anything else is unknown with a reason** from
`AgentAllowanceUnknown` — a failure to start, a timeout, a server that ended, a signed-out account (`not-signed-in`,
`allowance-not-reported`), or an answer that does not match what the validated version sends (`unrecognised-answer`,
which a stated value this reader cannot recognise also reads) — and is never a guess or a zero. The library keeps no
account id and no token. `reading.HasRoom` is false when one of the account's own windows (`Scope` null) is full, true when
every one shows room, and null otherwise: it is exactly the pool's `hasRoom`, and wiring the two is yours. A full scoped
week is not an account with no room; read `Windows` for a scope's own. **Not established:** the shape of a scoped row and
of a second Codex limit on a signed-in account — their captures are derived from the source, not recorded.
