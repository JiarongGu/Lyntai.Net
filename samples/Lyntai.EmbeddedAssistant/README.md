# Lyntai.EmbeddedAssistant — an assistant inside an application you already have

A village hall's calendar application gets an assistant. A volunteer brings two papers and a question; the assistant reads them,
looks in the application's own calendar, books an evening after asking, and keeps up when the volunteer changes their mind. What people
write is kept the moment they write it, and a process that dies loses none of it. No code repository, no agent program to install and no server. Where your
users do have an agent of their own, such as `claude` or `codex`, it can [take the matter over](#let-another-makers-agent-go-on) in the middle, and give it back.

```
dotnet run --project samples/Lyntai.EmbeddedAssistant             # try it: a console that is the application
dotnet run --project samples/Lyntai.EmbeddedAssistant -- check    # plays the story below and fails if any of it is untrue
```

Both run with no network: rules stand in for the model. Which side of the line each thing is on, and where ACP and MCP come in, is
[An assistant inside your own application](../../docs/agent-sessions.md#an-assistant-inside-your-own-application).

## Put it in your project

[Recipe](Recipe) is a class library, and any number of applications can reference the one project. It needs `Lyntai.Core` alone and
brings it along. Nothing of the calendar comes with it.

**1. Take it.** Copy the `Recipe` folder beside your application and say once, in a `Directory.Build.props` above both, which version of Lyntai it is
built with, the same as your other Lyntai packages:

```xml
<Project>
  <PropertyGroup><LyntaiVersion>the version you install</LyntaiVersion></PropertyGroup>
</Project>
```

Where your solution manages package versions centrally, a `PackageVersion` for `Lyntai.Core` says it instead. Then, in a `net10.0` project of your own, with `--version` where
it is not the newest release:

```bash
dotnet add reference ../Recipe/Lyntai.EmbeddedAssistant.Recipe.csproj
dotnet add package Lyntai.Providers.Basic
dotnet add package Lyntai.Storage.Sqlite
dotnet add package Lyntai.Tools.Mcp
dotnet add package Microsoft.Extensions.DependencyInjection
```

The store is your choice: `Lyntai.Storage.Basic` keeps readable files for one process at a time. `Lyntai.Tools.Mcp` is for [another maker's
agent](#let-another-makers-agent-go-on) alone. In a checkout of this repository the same project builds against the sources beside it, with a `ProjectReference` to each of the others too: take
all of Lyntai from the checkout or all of it from packages, never some of each.

**2. Write the rest.** This is a whole `Program.cs`, the lending book of a tool library. Every command is a process of its own over one database, and any of them may be killed
at any moment. The release check takes it from this page, installs it as above, has people write while another is answered, kills it, and changes who answers
(`docs/GATES.md` §`consumer-smoke`):

<!-- smoke: embedded -->
```csharp
using Lyntai;
using Lyntai.Agents;
using Lyntai.EmbeddedAssistant;
using Lyntai.Providers.ClaudeCli;
using Microsoft.Extensions.DependencyInjection;

// bring <who> <title> <text>       ask <who> <message id> <words>       answer       open
// hand <who> <claude|codex|own>    settle <who> <entry> <what became of it>
const string matter = "saturday";                          // any id your application has for it
var book = new LendingBook("loans.txt");                   // stands for your application
Task<string?>? line = null;

var services = new ServiceCollection();
services.AddLyntai(cfg => cfg
    .AddHttpProvider("chat", o =>                          // the model: any provider Lyntai has
    {
        o.BaseUrl = Environment.GetEnvironmentVariable("CHAT_URL") ?? "http://localhost:11434";
        o.Model = Environment.GetEnvironmentVariable("CHAT_MODEL") ?? "qwen3";
    })
    .UseSqliteStorage("assistant.db")                      // where its desk, its messages and its answers are kept
    .AddEmbeddedAssistant(new AssistantOptions
    {
        Role = "You help the volunteers of a tool library lend out its tools.",
        AgentTurn = id =>                                  // an agent is started in an empty folder, or it reads what lies beside your application
        {
            var empty = Directory.CreateDirectory("agent").FullName;
            return id == "claude" ? new ClaudeAgentOptions { Prompt = "", WorkingDirectory = empty, AllowedTools = ["mcp__lyntai__*"], StrictMcpConfig = true, SettingSources = [] }
                : new AgentSessionOptions { Prompt = "", WorkingDirectory = empty };
        },
    })
    .AddTool(_ => new FunctionTool("loans_list", (_, _) => Task.FromResult(book.AsText()), "Every tool that is lent out."))
    .AddTool(_ => new RecoverableFunctionTool("loan_add",
        (call, ct) => book.AddAsync(call.Key, DeskTools.Read(call.ArgumentsJson!, "tool"), DeskTools.Read(call.ArgumentsJson!, "to"), ct),
        (call, _) => Task.FromResult(book.Find(call.Key) is { } loan ? ToolCallFate.Done(loan) : ToolCallFate.NotDone),   // asked after a crash
        "Lend a tool to somebody.", """{"type":"object","required":["tool","to"],"properties":{"tool":{"type":"string"},"to":{"type":"string"}}}"""))
    .AddToolApprover(_ => new AskFirst(AskAsync))          // with none registered, every tool runs unasked
    .AddMcpToolHost()                                      // serves the desk and your tools to an agent
    .AddClaudeCliAgentSession(id: "claude")                // one line each for whoever may take over
    .AddAcpAgentSession("codex", command: "codex-acp"));

await using var app = services.BuildServiceProvider();
var (assistant, desk) = (app.GetRequiredService<Assistant>(), app.GetRequiredService<Desk>());
switch (args)
{
    case ["bring", var who, var title, var text]: await desk.BringAsync(matter, who, title, text); break;
    case ["ask", var who, var id, var words]:
        await assistant.PostAsync(matter, who, words, id); // kept before anything else happens to it; the same id again is the same message
        await ShowRepliesAsync(matter);
        break;
    case ["answer"]:                                       // when your application starts: what the last process had begun, or answered and not shown
        foreach (var left in await assistant.LeftOffAsync()) await ShowRepliesAsync(left);
        break;
    case ["hand", var who, var to]:                        // in the middle of a message too
        await assistant.HandOverAsync(matter, to == "own" ? null : to, who);
        await ShowRepliesAsync(matter);
        break;
    case ["open"]: foreach (var step in await assistant.LeftOpenAsync(matter)) Console.WriteLine($"[{step.Id}] {step.Text}"); break;
    case ["settle", var who, var entry, var words]: await assistant.SettleAsync(matter, entry, who, words); break;
}

async Task ShowRepliesAsync(string of)
{
    await foreach (var reply in assistant.AnswerAsync(of))
    {
        Console.WriteLine($"To {reply.Message.By}, {reply.Message.Reference}, from {reply.Agent ?? "the model"}: {reply.Problem ?? reply.Text}");
        foreach (var source in reply.Sources) Console.WriteLine($"  [{source.Id}] {source.State}: {source.Item?.Text}");
    }
    if ((await assistant.WaitingAsync(of)).Count > 0) Console.WriteLine("Somebody else is at work on it, and answers what waits.");
}

async Task<bool> AskAsync(string question, CancellationToken ct)
{
    Console.WriteLine($"{question} [y/N]");
    line ??= Task.Run(Console.ReadLine);                   // a question that was withdrawn leaves its line to the next one
    var typed = await line.WaitAsync(ct);
    line = null;
    return typed is "y";
}

// What reads runs; everything else asks.
sealed class AskFirst(Func<string, CancellationToken, Task<bool>> ask) : IToolApprover
{
    public async Task<ToolApprovalResult> ApproveAsync(ToolApprovalRequest call, CancellationToken ct = default) =>
        call.ToolName is "loans_list" or DeskTools.Find ? ToolApprovalResult.Approve
            : await DeskTools.AskAsync(call, call.ToolName == DeskTools.TakenBack ? DeskTools.QuestionFor(call.ArgumentsJson) : $"Run {call.ToolName} with {call.ArgumentsJson}?", ask, ct);
}

sealed class LendingBook(string file)
{
    public string AsText() => Lines().Length == 0 ? "Nothing is lent out." : string.Join("\n", Lines().Select(l => l.Split('\t')[1]));

    public string? Find(string key) => Lines().FirstOrDefault(l => l.StartsWith(key + "\t"))?.Split('\t')[1];

    public async Task<string> AddAsync(string key, string tool, string to, CancellationToken ct)
    {
        await File.AppendAllTextAsync(file, $"{key}\t{tool} to {to}\n", ct);              // what it did and which call it was, in one write
        Console.WriteLine($"[written down: {tool} to {to}]");
        await Task.Delay(TimeSpan.FromSeconds(int.Parse(Environment.GetEnvironmentVariable("LOAN_SECONDS") ?? "0")), ct);   // the label printer is slow
        return $"{tool} to {to}";
    }

    private string[] Lines() => File.Exists(file) ? File.ReadAllLines(file) : [];
}
```

- **Everything that changes something asks through `DeskTools.AskAsync`.** It puts one question at a time, and says what the person cannot know: that the tool was
  started before and never answered, that it already ran for this message, or that they said yes to the same call a moment ago. Whoever goes on with a message, or an
  agent that stopped waiting and calls again, would otherwise get a second yes for something that is done.
- **Post at any moment**, while another message is being answered too. `AnswerAsync` replies to all that wait, one after the other, and may be called
  after every post: a second call waits for the first and finds nothing left.
- **A message is over when you come back for the next reply.** Leave the loop at a reply, or die there, and it comes again under the same `reply.Message.Id`.
- **The person's stop button is `StopAsync`**, with the id of the message (`PostAsync` returns it, `WaitingAsync` lists it): it is never taken up again. The token
  you pass to `AnswerAsync` is for your application closing: what was begun is gone on with next time.
- **One that got no answer** (the model is down, say) is told with its `Problem` and is over too. To have it tried again, leave the loop there, or post it again.

- **Where several processes share the store**, one answers and the others are turned away with nothing to read. The one at work answers what they posted. If it dies, those
  messages are kept and nobody is told: `WaitingAsync` still lists them, and the next `AnswerAsync`, on any screen, goes on.

A tool that changes something is one more `AddTool`; make it a `RecoverableFunctionTool` where the application can look up whether it was done. [HallAssistant.cs](Host/HallAssistant.cs) is a whole one to write yours like: who the
assistant is, what it may call in the application, what a person is asked first and how an agent is started. The rest of [Host](Host) stays here:

| | |
|---|---|
| [HallCalendar.cs](Host/HallCalendar.cs) | stands for your application. It has no reference to Lyntai and did not change |
| [HallApp.cs](Host/HallApp.cs) | a private container, for an application that has none, and how a screen shows sources |
| [Program.cs](Host/Program.cs) | the console as a host: it reads replies at the start and after every line, takes the next line meanwhile, and stops a message with Ctrl+C |
| the stand-in model and agent, and the checks | the demonstration |

## Let another maker's agent go on

Your own model answers until you say otherwise. An agent your users have installed and signed in to can take a matter over with `HandOverAsync`, in the middle of a message too, and `null`
gives it back to your own model. Read the replies afterwards, as after a message. The program above has all it takes: `AddMcpToolHost` and one line for each agent.

- **It is told what your own model would be**: what is on the desk now, each thing with its number and who said it, the answers that still hold, what your tools
  did, each step nobody knows the end of, what an agent's list has left, and the message as it was written. **What was taken back it is never told**, and it starts no
  conversation it had before, because that would still hold it.
- **It acts through your application.** It reaches your tools and the desk over MCP for that one turn, and the same approver asks the person first. What it cites is checked as before.
- **Whoever is at work finishes the step it is in and lets go**, so nothing is left in doubt and the message gets one reply. `HandOverAsync` returns when that is done;
  the token ends the wait, and the choice stands.
- **The choice is kept with the matter**, on every screen and after a restart. `WhoAnswersAsync` tells it, and `reply.Agent` who gave an answer.
- **When its account runs out**, the reply says so (`Verdict` is `RateLimited`, or `AuthFailed` where it is not signed in). Leave the loop at that reply, hand the matter to
  somebody else and read on: the same message is gone on with, and what was done by then is told.
- **What nobody can look up, a person settles.** `LeftOpenAsync` lists the steps nobody knows the end of and the lists with something still to do; `SettleAsync` keeps what became
  of one, in the words of whoever looked. Of an agent's own tools (`Bash`, an edit) only a person can tell.

`AssistantOptions.AgentTurn` says how each agent is started; by default it may only read, in your application's working directory. What each needs beside that:

| | |
|---|---|
| `claude` | `new ClaudeAgentOptions { Prompt = "", AllowedTools = ["mcp__lyntai__*"] }`: run like this it asks nobody, so it must be told that it may call yours |
| a protocol agent | it has to take an HTTP MCP server, else the turn is refused and says so. Where it asks leave for each call, `ReadOnly` refuses that too: use `Write` with an approver of the door's |
| an HTTP model (`AddHttpAgentSession`) | `ToolPolicy = AgentToolPolicy.Write`, or it is given no tool at all |

Give it an empty `WorkingDirectory`, as [HallAssistant.cs](Host/HallAssistant.cs) does, or it can read whatever lies beside your application.

## The story it plays

1. Mei brings the choir's letter and the hall's rules, and asks which evening the choir can have. The answer cites the letter by number,
   and the screen shows the letter's own words under it.
2. She asks for the booking. The application asks her first; a no changes nothing, a yes is on the calendar.
3. "Make it 90 people, not 60." Sixty is taken back and the day she named in the same sentence stays.
4. The letter is replaced from another screen. The first answer is now marked as resting on something that no longer holds.
5. The rules are withdrawn. Asked again, the assistant says the desk does not tell; it does not repeat its own earlier answer.
6. The process ends. Tom opens the matter with another model and no session id, and is told that the booking no longer fits the letter,
   and how many people are coming, in Mei's words.
7. The process is killed when the letters are out and nobody was told, with a second message waiting. The next one goes on with no new word:
   both messages get their reply, each once, and nothing is sent again.
8. Tom hands the matter to another maker's agent. It knows the 90 people in Mei's words and nothing of the 60 or of the withdrawn rules, reads the calendar, books an evening
   after the application has asked, and Mei takes it back. Then it is cut short in every way: by a limit, by another screen while it works, by the end of the process.

## What holds it together

- **The desk belongs to the matter**, not to a person, a conversation or a model. It keeps papers and sentences as they were given, each
  with a number. Every turn is built from what is on it now, so whoever takes over needs nothing else.
- **Your application's data is not copied.** The model reads it through your tools at the moment it is needed.
- **Taking back is one change in the store.** What is taken back stays readable by number, with the reason, and is never read as true again.
- **A model proposes; the person's words decide.** To take something back it must quote the new message exactly, and name an item it was
  shown. A quote that is not in the message is refused before anyone is asked.
- **What reads runs; everything else asks**, a tool you add later included.
- **An answer is checked after it is written.** Each number it cites is one it was shown and that still holds, or it is marked.
- **An earlier answer goes back to a model only while all it cites holds.** This is how withdrawn material usually returns. That a question had its answer is told all the same, or
  the next one takes it up again.
- **What is written is kept before anything else happens to it, and a tool is written down before it runs**, so a failed, stopped or killed turn loses neither.
- **There is one queue, and it is the record.** Your model's loop is opened on `SessionContextLog` like any agent, so messages, whose turn it is and what was cut off are
  kept in your store, and nothing waits in memory (**D433**).
- **A step cut off half way is looked up where it can be**, whether a person stopped it or the process died. A `RecoverableFunctionTool` says itself what became of the
  call: `calendar_book` looks in the calendar, and the next turn is told the answer.
- **What was done for a message goes with it to whoever goes on**, every step of it, and `DeskTools.AskAsync` says so before one runs again.
- **One that cannot be looked up is told as one nobody knows the end of.** The next turn is told to look before it runs it again, and `DeskTools.AskAsync` says so
  to the person. The same tool answering later closes it, and a run the person refused does not. The steps are kept by `SessionContextLog`, the record [any agent goes on from](../../docs/agent-sessions.md#go-on-where-another-agent-or-process-left-off).

## A real model

Change the registration line. `dotnet run … -- --ollama qwen3` does it for a local Ollama; a hosted model is `AddOpenAiProvider` or any
other backend Lyntai has. A model with no tool support of its own works too: the loop speaks a prompt protocol to it,
which the second stand-in checks. To let people choose while the application runs, register both and store a route, as `/model` does here
(`lyntai.route.assistant` in the key-value store). A stored route also wins over `LYNTAI_DEFAULT_CANDIDATES`, a machine-wide variable that
otherwise overrides the order in your code.

## Why it is not built on `IChatOrchestrator`

That is the shorter way in, and the right one when nothing said is ever corrected. With `AddMemory()` behind it, "The rehearsal is on
Friday", then "No, on Saturday", then "Which day?" put both sentences and both earlier answers in the prompt (run against this tree). It
remembers each exchange as one text and offers no handle to end it by. So this uses the parts beneath: `IToolLoop`, `IToolApprover`, a
graph memory engine and `IConversationStore`.

## Limits

- **It is source you copy, and not a package** (**D435**). The released 3.5.3 packages cannot take an entry back or keep the same words twice, so it does not compile against them. It does
  against packages made from this tree, which `node devtools/dev.mjs consumer-smoke --candidate` checks and keeps.
- **Published as a single file it works. Published trimmed**, the recipe itself does too, over `Lyntai.Storage.Basic`; the SQLite and PostgreSQL stores cannot be trimmed ([per package](../../docs/AOT.md)).
- **No real model has been measured with it.** The checks show what the recipe holds whatever a model does; how often one cites well, or
  notices that someone changed their mind, is yours to try. If it misses a change, both sentences stay on the desk in the order they were
  said, and the person can withdraw one.
- **A cited number means "shown, and still holds"**, not "supports this sentence". Show the words beside it, as the console does.
- **A turn sends the desk to your model's provider**: the newest 8 papers, 6,000 characters of each, and the newest 20 sentences, plus as
  many older ones that share words with the message. The rest is found with `desk_find`, by words and not by meaning.
- **Taken back is not erased.** To delete a matter, call `ForgetAsync` on the `desk` engine (`IForgettableMemory`) and
  `DeleteThreadAsync` on `IConversationStore`.
- **One process at a time on one folder** with file storage. Use a database where several must share it. One of them then answers while the others are turned
  away, and a reply can be shown by two: keep the ids. Of a process that died on **another machine**, or in a container that was started again, nobody can tell, so nothing goes on until you pass `takeOver: true`.
- **Another maker's agent may stop waiting for the person.** Its own limits hold while your question is on the screen. A yes that comes after it gave up still runs the tool, and is recorded;
  one that comes after its turn has ended does nothing. If it calls again, the second question waits for the first and says that the first had its yes.
- **A call an agent had announced and the person had not said yes to** when the process died is told as started, though nothing ran: only of your own model's calls is it known that they did not.
- **Seen with a signed-in agent**: `claude` 2.1.355 on a small invented matter, six short messages (2026-12-25). It took the 60 back and left the evening standing, did not know the withdrawn deposit, cited by number,
  was killed while the person was being asked and went on after the restart with one booking made, and let go when asked. In one answer it still called earlier questions open that had been answered.
  `codex` has run on a stand-in alone.
- **Whether a step that was cut off did its work is known only where your tool can say so.** A tool of yours that throws half way is recorded with its
  error and not with how far it got. Make each one do all of its work or none, and keep the key a `RecoverableFunctionTool` is given with what it does.
- **A question to the person waits until it is answered or the turn is stopped**, and holds up that desk alone.
