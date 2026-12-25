# Lyntai guide

The consuming reference for [Lyntai](../README.md): every feature, the semantics it guarantees, and a sample
for each. The [README](../README.md) is the overview, the quickstart and the package list. Agent sessions and
long-term memory have guides of their own, `docs/agent-sessions.md` and `docs/memory.md`; tools and MCP are here,
under [Tool-calling](#tool-calling-lyntaiagents).

**This guide documents the working tree, not only the newest package**: anything that has not shipped yet is
listed under `## Unreleased` in `CHANGELOG.md`, so check there before assuming a member below is in the
version you installed.

## Contents

- [When to use Lyntai, and when not to](#when-to-use-lyntai-and-when-not-to)
- [Start with only what you use](#start-with-only-what-you-use)
- [Start from a scenario](#start-from-a-scenario)
- [Install and compose](#install-and-compose)
- [Coming from an earlier version: a new database](#coming-from-an-earlier-version-a-new-database)
- [The semantics you're getting (design §6)](#the-semantics-youre-getting-design-6)
- [Structured output](#structured-output)
- [Governance: response cache, usage budget, rate limit](#governance-response-cache-usage-budget-rate-limit)
- [Named memory engines](#named-memory-engines)
- [Graph memory — forgetting, relinking, and a cheap first load](#graph-memory--forgetting-relinking-and-a-cheap-first-load)
- [Semantic memory](#semantic-memory)
- [Observability](#observability)
- [Bring your own resources](#bring-your-own-resources)
- [Backend self-maintenance: version · upgrade · pinned install · auth](#backend-self-maintenance-version--upgrade--pinned-install--auth)
- [CLI backends: `claude`, `codex`, or your own (`CliProviderEngine` + an `ICliBackend`)](#cli-backends-claude-codex-or-your-own-cliproviderengine--an-iclibackend)
- [When your users own the backend configuration (`Lyntai.Inference`)](#when-your-users-own-the-backend-configuration-lyntaiinference)
- [Bridging a backend Lyntai has no provider for (`AddBridgeProvider`)](#bridging-a-backend-lyntai-has-no-provider-for-addbridgeprovider)
- [Local in-process inference (`Lyntai.Providers.LlamaSharp`)](#local-in-process-inference-lyntaiprovidersllamasharp)
- [Tool-calling (`Lyntai.Agents`)](#tool-calling-lyntaiagents)
- [Image, video, audio and 3D: through a tool or MCP](#image-video-audio-and-3d-through-a-tool-or-mcp)
- [CLI-agent session vs `IToolLoop` (`IAgentSession`)](#cli-agent-session-vs-itoolloop-iagentsession)
- [Durable jobs (`Lyntai.Jobs`)](#durable-jobs-lyntaijobs)
- [Guards, orchestration, secrets, vision](#guards-orchestration-secrets-vision)

## When to use Lyntai, and when not to

Lyntai is a library a .NET application links in. It has no server, no UI and no language other than C#.

**It fits when** the model calls, the memory and the governance belong inside your own process:

- **One application, several backends.** A hosted model first, a local `llama-server` or Ollama as the
  offline backstop, the signed-in `claude` or `codex` CLI with no API key: all candidates behind one
  `ITextClient`, with failover, retries and dead-host cooldown, and no proxy to run.
- **Memory that lives in your database.** The memory engines store on SQLite, PostgreSQL, files or in memory
  beside your own tables. The graph engine decays by interference rather than the clock, buries rather than
  deletes, and removes only when asked: `ForgetAsync` for a user's withdrawal, `PruneAsync` for capacity.
- **One set of controls on every call.** The response cache, usage budget and rate limit sit on the front
  door, so the tool loop, the scorers and memory's own model calls pass through them; a tool approver sees
  every tool call, whichever path runs it.

**Reach for something else when:**

- **You are building on Microsoft Agent Framework or `Microsoft.Extensions.AI`.** Lyntai ships no adapter
  package for either (`docs/DECISIONS.md` D146), and its public seams cover both directions: an `IChatClient`
  enters through [`AddBridgeProvider`](#bridging-a-backend-lyntai-has-no-provider-for-addbridgeprovider), and
  Lyntai leaves as one through a small class you own — both tested, and copied from the tested files, in
  [`docs/extensions-ai.md`](extensions-ai.md). Lyntai has a tool loop and durable jobs, not a multi-agent
  workflow graph. If those abstractions are what you want, build the agents on Agent Framework and keep Lyntai
  for what sits under them: routing, fallback, budget and memory.
- **You need a gateway many services share.** LiteLLM is a proxy: one endpoint for every language and
  team, virtual keys, central spend tracking and a provider catalogue far wider than Lyntai's. Lyntai's
  budget and rate limit are per process unless you back them with shared state (`UsePostgresUsageTracking`
  for the budget, an `IRateLimiter` of your own for the rate). The two compose: LiteLLM speaks OpenAI's
  schema, so `AddHttpProvider` can point at it.
- **You want a memory service that extracts facts for you.** Mem0 and Zep turn conversations into facts
  and user profiles with a model, and Zep tracks when a fact stopped being true. Lyntai stores what you write
  (subject annotation is opt-in, `AddMemoryAnnotation()`); it does not extract facts, and a fact stops being true
  only when the caller says so: a `MemoryWrite` can carry valid time (`ValidFrom`, `ValidTo`) and `Supersedes`,
  which ends the entry it names without deleting it. The graph engine holds that; the keyword, semantic and
  curated engines refuse a write that states any. Nothing is inferred from similar text, so an entry nobody
  supersedes only fades as newer material is written and recalled; it is never marked false. They also serve
  many languages over HTTP, which Lyntai does not.

## Start with only what you use

Three uses that need nothing of each other, and then one application that joins two of them. Each program is a whole
`Program.cs` for `dotnet new console`, and installs only what its commands name. The release check takes these programs
from this page and runs each against the packages (`docs/GATES.md` §`consumer-smoke`). To put an assistant into an application you
already have, take the recipe and the program of [the embedded
assistant](../samples/Lyntai.EmbeddedAssistant/README.md#put-it-in-your-project).

### Only text

One package, one backend, one call. Any server that speaks OpenAI's schema will do, a local one included:

```bash
dotnet add package Lyntai.Providers.Basic
```

<!-- smoke: text -->
<!-- compile-given: string[] args; -->
```csharp
using Lyntai;
using Lyntai.Inference;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddLyntai(cfg => cfg.AddHttpProvider("chat", o =>
{
    o.BaseUrl = Environment.GetEnvironmentVariable("CHAT_URL") ?? "http://localhost:11434";
    o.Model = Environment.GetEnvironmentVariable("CHAT_MODEL") ?? "qwen3";
}));

await using var sp = services.BuildServiceProvider();
var reply = await sp.GetRequiredService<ITextClient>()
    .CompleteAsync(new TextRequest { Messages = [TextMessage.User(args[0])] });

Console.WriteLine(reply.Verdict.IsOk() ? reply.Text : $"{reply.Verdict}: {reply.Detail}");   // a failure is a value
```

The only text backend registered is the one that is called (**D420**). With two or more, `UseDefaultCandidates("chat", …)`
says which comes first; release 3.5.3 needs that line for one as well.

### Only memory

No model, no server and no database: one Markdown file a memory, under a folder you name. Another run of the program finds
what this one wrote.

```bash
dotnet add package Lyntai.Storage.Basic
dotnet add package Microsoft.Extensions.DependencyInjection
```

<!-- smoke: memory -->
<!-- compile-given: string[] args; -->
```csharp
using Lyntai;
using Lyntai.Memory;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddLyntai(cfg => cfg
    .UseFileSystemStorage(o => o.Root = "notes")
    .AddMemory());

await using var sp = services.BuildServiceProvider();        // disposing it lets go of the folder
var memory = sp.GetRequiredService<IMemoryEngineFactory>().Get();

if (args[0] == "add")
{
    await memory.RememberAsync(new MemoryWrite("me", "notes", args[1]));   // whose, which part, what
}
else
{
    var found = await memory.RecallAsync(new MemoryQuery("me", Query: args[1], Detail: MemoryDetail.Full));
    foreach (var item in found.Items) Console.WriteLine(item.Content);
}
```

`dotnet run -- add "The spare key is with Mei"`, then `dotnet run -- find "spare key"`. A query needs no setup for a
language written without spaces. For a database, replace `Lyntai.Storage.Basic` with `Lyntai.Storage.Sqlite` and the
storage line with `UseSqliteStorage("notes.db")`. Finding by meaning needs an embedder: [Semantic memory](#semantic-memory). To correct a
fact, read what held before and withdraw it, go on with [the longer program](memory.md#correct-a-fact-read-what-held-then-and-withdraw-it-across-restarts).

### Only an agent

Start an agent that speaks the Agent Client Protocol, run one turn and stop it. The agent brings its own sign-in, tools and
model:

```bash
dotnet add package Lyntai.Providers.Basic
```

<!-- smoke: agent -->
<!-- compile-given: string[] args; -->
```csharp
using Lyntai;
using Lyntai.Agents;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddLyntai(cfg => cfg.AddAcpAgentSession("claude", command: "claude-agent-acp"));

await using var sp = services.BuildServiceProvider();
var agent = sp.GetRequiredKeyedService<IAgentSession>("claude");

var turn = await agent.RunAsync(new AgentSessionOptions
{
    Prompt = args[0],
    ResumeToken = args.Length > 1 ? args[1] : null,          // an earlier turn's session id carries it on
    WorkingDirectory = Environment.CurrentDirectory,
});                                                          // read-only, unless a ToolPolicy says otherwise

Console.WriteLine(turn.IsError ? $"{turn.Verdict}: {turn.Diagnostic}" : turn.FinalText);
Console.WriteLine($"session {turn.SessionId}");
```

`AddAcpAgentSession` is not in release 3.5.3; there, `AddClaudeCliAgentSession()` or `AddCodexCliAgentSession()` drives the
CLI itself. Which project a turn belongs to and how several agents share work stay your application's:
[`docs/agent-sessions.md`](agent-sessions.md) is what the session promises, and its [first program](agent-sessions.md#one-agent-session-from-start-to-close)
goes on from this one: a permission asked, a turn stopped, a failure read, and the agent closed.

### Several modules, one `AddLyntai`

A container has one `AddLyntai` call, and a second one throws. So a module does not call it: it offers an extension on
`LyntaiBuilder` that registers its own part, and the application calls them all. Here notes and assistants know nothing of
each other. The application puts what is remembered in front of whichever assistant is asked, and keeps the answer with who
gave it, in which session and from which entries, so another assistant can take over and the answer can be traced:

```bash
dotnet add package Lyntai.Providers.Basic
dotnet add package Lyntai.Storage.Basic
```

<!-- smoke: modules -->
```csharp
using Lyntai;
using Lyntai.Agents;
using Lyntai.Memory;
using Microsoft.Extensions.DependencyInjection;

public static class NotesModule
{
    public static LyntaiBuilder AddNotes(this LyntaiBuilder cfg) => cfg
        .UseFileSystemStorage(o => o.Root = "notes")
        .AddMemory("notes");                                 // an engine name of its own
}

public static class AssistantsModule
{
    public static LyntaiBuilder AddAssistants(this LyntaiBuilder cfg) => cfg
        .AddAcpAgentSession("claude", command: "claude-agent-acp")
        .AddAcpAgentSession("codex", command: "codex-acp");
}

public static class App
{
    public static async Task Main(string[] args)             // <assistant> <question>
    {
        var services = new ServiceCollection();
        services.AddLyntai(cfg => cfg.AddNotes().AddAssistants());

        await using var sp = services.BuildServiceProvider();
        var notes = sp.GetRequiredService<IMemoryEngineFactory>().Get("notes");
        var known = (await notes.RecallAsync(new MemoryQuery("project", Query: args[1], Detail: MemoryDetail.Full))).Items;

        foreach (var item in known)
            Console.WriteLine($"from {item.Reference.Id}, by {item.Metadata?.GetValueOrDefault("assistant")}");

        var turn = await sp.GetRequiredKeyedService<IAgentSession>(args[0]).RunAsync(new AgentSessionOptions
        {
            Prompt = string.Join("\n", [.. known.Select(i => $"[{i.Reference.Id}] {i.Content}"), args[1]]),
            WorkingDirectory = Environment.CurrentDirectory,
        });
        Console.WriteLine(turn.IsError ? $"{turn.Verdict}: {turn.Diagnostic}" : turn.FinalText);
        if (turn.IsError) return;

        await notes.RememberAsync(new MemoryWrite("project", "answers", $"{args[1]} {turn.FinalText}",
            Metadata: new Dictionary<string, string>
            {
                ["assistant"] = args[0],
                ["session"] = turn.SessionId ?? "",
                ["basis"] = string.Join(' ', known.Select(i => i.Reference.Id)),
            }));
    }
}
```

What the modules share, and who decides it:

- **Each `Use*Storage` domain goes to the first call that serves it**, so an application that wants one database calls its own
  storage line before the modules.
- **`UseDefaultCandidates` replaces the whole list**, so only the application calls it, and once. A module that needs a
  certain order takes a client of its own: `AddTextClient("notes", c => c.UseProviders("ollama"))`.
- **Names are the container's.** A memory engine or a named client whose name is taken throws where it is registered. Of two
  agent sessions with one id the last is used, so a module's ids want a prefix of its own.

## Start from a scenario

Three larger programs, each compiled against the library on every `verify`. The sections below hold the
semantics.

**Routed text with a fallback and a hard token cap.** The hosted model answers when its key is set. Without
one it answers `NotConfigured`, and the router moves on to the local server with no cooldown:

```csharp
using Lyntai;
using Lyntai.Inference;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddLyntai(cfg => cfg
    .AddOpenAiProvider(apiKey: Environment.GetEnvironmentVariable("OPENAI_API_KEY") ?? "", model: "gpt-4o-mini")
    .AddLlamaProvider()                                 // llama-server on localhost:8080, the offline backstop
    .UseDefaultCandidates("openai", "llama")
    .ConfigureRouting(r => r.Retry(ProviderVerdict.Failed, 1))
    .AddUsageBudget(b =>
    {
        b.MaxTokens = 2_000_000;                        // for the whole process
        b.ReserveTokens = 8_000;                        // held per call while it runs: a hard cap while no call uses more
    }));

await using var sp = services.BuildServiceProvider();
var llm = sp.GetRequiredService<ITextClient>();
var reply = await llm.CompleteAsync(new TextRequest
{
    Messages = [TextMessage.User("Summarize RFC 9110 in one line.")],
    MaxTokens = 1_000,                                  // bounds the reply, so the hold above covers the call
});
Console.WriteLine(reply.Verdict.IsOk() ? reply.Text : $"{reply.Verdict}: {reply.Detail}");
```

**Long-term memory for an assistant.** Remember under a task (here, one user) and a scope. A later turn
recalls what is relevant into its prompt, and a withdrawal removes the user's material:

```csharp
using Lyntai;
using Lyntai.Cortex;
using Lyntai.Inference;
using Lyntai.Memory;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddLyntai(cfg => cfg
    .AddClaudeCliProvider()
    .UseDefaultCandidates("claude-cli")
    .UseSqliteStorage("assistant.db")                   // the graph engine persists here
    .AddMemory());                                      // one engine, "default", behind IPromptComposer

await using var sp = services.BuildServiceProvider();
var memory = sp.GetRequiredService<IMemoryEngineFactory>().Get();
await memory.RememberAsync(new MemoryWrite("user-42", "profile", "Prefers metric units."));
await memory.RememberAsync(new MemoryWrite("user-42", "travel", "Is going to Kyoto in April."));

var question = "What should I pack?";
var prompt = await sp.GetRequiredService<IPromptComposer>()
    .ComposeAsync(question, taskKey: "user-42", query: question);
var reply = await sp.GetRequiredService<ITextClient>()
    .CompleteAsync(new TextRequest { Messages = [TextMessage.User(prompt)], Consumer = "assistant" });

if (memory is IForgettableMemory forgettable)
    await forgettable.ForgetAsync("user-42");           // every scope of the task
```

**Tool calling with approval.** Every tool call passes the registered approvers before it runs. A refusal
reaches the model as the tool's result, and the run goes on:

```csharp
using Lyntai;
using Lyntai.Agents;
using Lyntai.Inference;
using Microsoft.Extensions.DependencyInjection;

public sealed class ConfirmSends : IToolApprover
{
    public Task<ToolApprovalResult> ApproveAsync(ToolApprovalRequest call, CancellationToken ct = default)
    {
        if (!call.ToolName.StartsWith("send_", StringComparison.Ordinal))
            return Task.FromResult(ToolApprovalResult.Approve);
        Console.Write($"Allow {call.ToolName}({call.ArgumentsJson})? [y/N] ");
        return Task.FromResult(Console.ReadLine() == "y"
            ? ToolApprovalResult.Approve
            : ToolApprovalResult.Deny("the user declined to send this"));
    }
}

public static class SupportAgent
{
    public static async Task RunAsync()
    {
        var services = new ServiceCollection();
        services.AddLyntai(cfg => cfg
            .AddOllamaProvider(model: "qwen3")
            .UseDefaultCandidates("ollama")
            .AddTool(_ => new FunctionTool("lookup_order",
                (args, ct) => Task.FromResult("""{"status":"shipped"}"""), "Look up an order by id"))
            .AddTool(_ => new FunctionTool("send_email",
                (args, ct) => Task.FromResult("sent"), "Email the customer"))
            .AddToolApprover<ConfirmSends>());

        await using var sp = services.BuildServiceProvider();
        var result = await sp.GetRequiredService<IToolLoop>().RunAsync(new TextRequest
        {
            Messages = [TextMessage.User("Where is order 1187? Email the customer the answer.")],
            Consumer = "support",
        });
        Console.WriteLine(result.Verdict.IsOk() ? result.Answer : $"{result.Verdict}: {result.Detail}");
    }
}
```

## Install and compose

```bash
dotnet add package Lyntai                  # the recommended STARTING set — 5 of the 10 packages
dotnet add package Lyntai.Storage.Sqlite   # a database (the bundle persists only as files, once you name a root)
```

**`Lyntai` is a starting set, not the whole library.** Nothing persists until you either name a root with
`UseFileSystemStorage` (the six domains a person reads — keys, prompts, conversations, task and curated
memory, the memory engine's graph — not jobs or the cache) or add `Lyntai.Storage.Sqlite` or `.Postgres`. The
five packages left out carry a native payload, a platform-specific API or a server dependency
(`docs/DECISIONS.md` D26).

**Size.** An unused dependency costs nothing at runtime, because an assembly loads on first type reference;
to keep one out of your publish output, reference only the packages you use or publish trimmed
(`PublishTrimmed=true`). `docs/AOT.md` has the measured footprint.

Then compose in DI:

```csharp
using Lyntai;                       // the builder + Add*/Use* extensions
using Lyntai.Cortex.Scorers;
using Microsoft.Extensions.DependencyInjection;

services.AddLyntai(cfg =>
{
    cfg.AddClaudeCliProvider();                          // spawns the authenticated `claude` CLI, no API key
    cfg.AddHttpProvider("ollama", o => o.BaseUrl = "http://localhost:11434");
    cfg.UseSqliteStorage("app.db");                      // all storage domains, their tables made on startup
    cfg.AddScorer<OutcomeScorer>();                      // eval dimensions are DI registrations
    cfg.AddScorer<RelevancyScorer>();                    // (this one is an LLM judge through the router)
    cfg.UseDefaultCandidates("claude-cli", "ollama");       // router fallback order
});
```

Then inject the front door. **To your app, Lyntai behaves like one LLM provider** — `ITextClient` has
`IModelProvider`'s shape, and candidate order, fallback, and dead-host handling happen invisibly behind it:

```csharp
public sealed class MyFeature(
    ITextClient llm,
    IPromptRegistry prompts, IPromptComposer composer,
    IScoringService scoring, ITraceService traces, IMemoryStore memory)
{
    public async Task<string> AskAsync(string question, CancellationToken ct)
    {
        var prompt = await prompts.RenderAsync("myfeature.ask",
            "Answer briefly: {question}", new Dictionary<string, string> { ["question"] = question }, ct);
        prompt = await composer.ComposeAsync(prompt, taskKey: "myfeature", ct: ct); // + recalled context

        var reply = await llm.CompleteAsync(
            new TextRequest { Messages = [TextMessage.User(prompt)], Consumer = "myfeature" }, ct);
        return reply.Verdict.IsOk() ? reply.Text : throw new InvalidOperationException(reply.Detail);
    }
}
```

(`ITextRouter` stays available for call sites that genuinely need their own candidate list.)

`ProviderVerdict` carries three call-site predicates — `IsOk()`, `IsTransient()` ("may the same request
succeed later?", true for `Failed`/`Timeout`/`RateLimited`) and `IsBlameless()` (the backend declined without
anything being wrong with it). They hang off the enum, so they read the same off `TextResponse`, `TextChunk`,
`SessionEnded`, `AgentSessionResult` and `ToolLoopResult`.

## The semantics you're getting (design §6)

- **Fallback router:** candidates are deduped and tried in order; `Failed`/`Timeout` advances,
  `RateLimited` puts that host on immediate cooldown and advances to the next candidate (a 429 is
  terminal for the host's window, not for the fleet), `Refused` surfaces with no fallback (content
  policy follows the prompt, not the host).
- **A backend you listed but never configured is skipped, not benched** — a 401/403 to a call that carried
  no credentials is `NotConfigured`, and the router advances with no cooldown and no dead-host penalty
  (`AuthFailed`, a supplied key that got rejected, still cools the host). A blameless verdict never *masks* a
  real one: if one candidate is down and the next is unconfigured, you're told about the outage.
- **Streaming never falls back after the first token** — pre-content failures move to the next
  candidate, mid-stream errors pass through unchanged (your consumer never sees duplicated output).
- **Per-request refusal check** — set `TextRequest.RefusalPattern` (a regex) and an otherwise-`Ok` reply
  whose text matches surfaces as `Refused`. Screened at the outermost front-door layer, so even a cached hit
  is re-checked.
- **Dead-host cooldown** instead of exponential backoff; any success resets.
- **Per-request timeout** — set `TextRequest.TimeoutSeconds` (or a per-consumer `TimeoutByConsumer` default)
  when one call legitimately runs far longer than the global `ProviderTimeout`, without inflating every short
  call. Precedence: request → consumer → global; only the request's own value is clamped, to
  `MaxProviderTimeout`.
- **All of the above is the default `RoutingPolicy` — tune it without a fork.** Retry a transient
  fault on the same candidate before failing over, override what each verdict does, cool by
  `(provider, model)` instead of whole-host, or drop the default exemption that keeps a sole candidate live:
  ```csharp
  cfg.ConfigureRouting(r =>
  {
      r.Retry(ProviderVerdict.Failed, 1);                     // one retry before advancing
      r.CooldownScope = CooldownScope.ProviderAndModel;  // per-model rate-limit cooldown
      r.On(ProviderVerdict.RateLimited, FallbackAction.Surface); // e.g. don't fall back on 429
  });
  ```
- **Prompt overrides** live in the key-value store under `lyntai.prompt.<name>`; an override that
  drops a `{placeholder}` present in the default is rejected (falls back to the default, with a warning).
- **Memory recall is bounded and fail-open:** `IMemoryStore` caps entries per (task, scope), degrades from an
  index match to a substring match to the most recent, and never throws on a query it cannot match. Composing
  over an engine is fail-open too: a faulting engine leaves your prompt as it was, and only your own
  cancellation or mistake (an unknown lens or ranking name, an incoherent reading) reaches you (**D255**).
- **Recall is not English-only, and needs no setup to not be.** A query splits into words for a spaced
  script and character **trigrams** for one without spaces, the same way on every backend, so
  `"我的配偶叫什么名字"` finds `"我的配偶是爱丽丝"`. Backends differ in how they RANK matches, never in which they
  find (**D55**).
- **A model can learn what a fact is about** (`AddMemoryAnnotation()`) **or judge which recalled entries
  answered** (`AddMemoryVerification()`), each opt-in: `docs/memory.md` is the contract.
- **Name an LLM client per use.** `AddTextClient("memory-fast", c => c.UseProviders("ollama", "openai"))`,
  resolved through `ITextClientFactory`. A name selects backends — its **fallback order** — never
  permissions: every named client carries the same cache, budget, rate limit and refusal screening.
- **The memory store is bounded out of the box:** the default `MemoryEvictionPolicy` keeps a **500-entry
  per-scope FIFO cap**. Change it with `ConfigureMemoryEviction(p => …)` (count cap, default TTL, character
  budget, FIFO or LRU) or the `LYNTAI_MEMORY_*` env family; `MemoryEvictionPolicy.Manual` hands size back to
  your app. `AddMemoryPruneJob(cron, …)` is the scheduled form, a recurring durable job that removes expired
  and aged-out entries from the keyword store and, for a job naming a `taskKey`, prunes every memory engine
  that supports pruning too (your app owns the pump).
- **Curated memory catalog** (`ICuratedMemoryStore`) for hand-managed context: entries grouped by `Kind`,
  each enabled, disabled and edited individually, an app-owned `Metadata` map queryable by exact key/value,
  keyword `SearchAsync`, and per-kind prompt sections from `CuratedMemorySections.Compose`. Every entry
  carries a `Revision`, and when two writers may edit one entry, the `IRevisionedCuratedMemoryStore` overload
  `UpdateAsync(id, expectedRevision: entry.Revision, …)` refuses a stale edit as `CuratedUpdateOutcome.Stale`
  rather than overwriting the other writer's; every shipped store implements it.
- **Env overrides beat code config:** `LYNTAI_TIMEOUT_SECONDS`, `LYNTAI_MAX_TIMEOUT_SECONDS`,
  `LYNTAI_DEADHOST_THRESHOLD`, `LYNTAI_DEADHOST_COOLDOWN_SECONDS`, `LYNTAI_DEFAULT_CANDIDATES`
  (`providerId[:model],…`), `LYNTAI_MODEL_<CONSUMER>` (+ `LYNTAI_DEFAULT_MODEL` alias),
  `LYNTAI_RETRY_FAILED`/`_TIMEOUT`/`_BACKOFF_SECONDS`, `LYNTAI_COOLDOWN_SCOPE`,
  `LYNTAI_TOOL_LOOP_MAX_ITERATIONS`/`_MAX_CALLS_PER_TURN`, `LYNTAI_CACHE_TTL_SECONDS`/`_MAX_ENTRIES`,
  `LYNTAI_MEMORY_MAX_ENTRIES`/`_EVICTION` (`Fifo`|`Lru`)/`_TTL_SECONDS`/`_MAX_CHARS`,
  `LYNTAI_BUDGET_MAX_COST_USD`/`_MAX_TOKENS`, `LYNTAI_RATELIMIT_PERMITS_PER_SECOND`/`_BURST`/`_MAX_WAIT_SECONDS`,
  the durable-jobs family `LYNTAI_JOBS_LEASE_SECONDS`/`_POLL_SECONDS`/`_MAX_ATTEMPTS`/`_BACKOFF_SECONDS`/`_DEFAULT_CONCURRENCY`/`_MAX_STEP_LOG`,
  and `LYNTAI_PROVIDER_CMD` (point the CLI provider at a stub — how the tests/e2e spend zero tokens).
- **Shared-database safe:** every SQLite object Lyntai creates is prefixed `lyntai_` (including the
  migration version table), so `UseSqliteStorage` can point at an existing app database. One that already holds the data of an
  earlier Lyntai is [imported into a new file](#coming-from-an-earlier-version-a-new-database) instead.
- **Mix storage backends per domain:** the DI container is the registry — `UseSqliteStorage(path)` for most
  domains, then override one (`services.AddSingleton<IMemoryStore>(...)`, last registration wins). Among the
  `Use*Storage` helpers the FIRST wins: `UseFileSystemStorage(o => o.Root = …)` before `UseSqliteStorage(path)`
  puts its six domains in files and leaves the rest to SQLite.

## Coming from an earlier version: a new database

3.5.3 and earlier kept their data in a shape this version does not work on where it stands. An application starts a **new** SQLite
database and brings the old one's contents over, once. The old file is only read, so the old version still opens it. This is a whole
`Program.cs`; the release check runs it from the packages, on a database the released 3.5.3 wrote.

```bash
dotnet add package Lyntai.Storage.Sqlite
```

<!-- smoke: import -->
<!-- compile-given: string[] args; -->
```csharp
using Lyntai;
using Lyntai.Memory;
using Lyntai.Storage.Sqlite;
using Microsoft.Extensions.DependencyInjection;

const string old = "app.db", database = "app-2.db";
if (File.Exists(old) && !File.Exists(database))          // once: the new file appears whole or not at all
{
    var import = SqliteDatabaseImport.Run(old, database);
    Console.WriteLine($"brought {import.Imported.Values.Sum()} rows");
    foreach (var left in import.Left) Console.WriteLine($"left {left.Rows} in {left.Name}: {left.Why}");
}

var services = new ServiceCollection();
services.AddLyntai(cfg => cfg.UseSqliteStorage(database).AddMemoryEngine("notes", e => e.UseGraph()));
await using var sp = services.BuildServiceProvider();
var notes = sp.GetRequiredService<IMemoryEngineFactory>().Get("notes");

var found = await notes.RecallAsync(new MemoryQuery("hall", null, args[0], 3, Detail: MemoryDetail.Full) { Lens = MemoryLenses.Lookup });
foreach (var item in found.Items) Console.WriteLine($"[{item.Reference.Id}] {item.Content} ({item.Metadata?["source"]})");
```

**Stop the old application first.** On Windows a file that is still open is refused; elsewhere nothing says so, and what is written after the
copy stays behind. While it runs, the import needs about three times the old file's size on the new file's disk, and a small database a few times more. One run on
one machine took 12 seconds for 107 MB: 20,000 entries, 100,000 links and 20,000 vectors.

**What it does to your files.** It reads the old one, works in a folder it makes for itself beside the new one (`app-2.db.importing-` and a random name), and deletes that folder and
nothing else.

- **An import that fails, or finds the disk full, leaves no new database.** Run it again.
- **One whose process is killed leaves its folder too**, with a copy of the old database in it. It is in no later import's way. Delete it when no import is running.
  The result's `NotDeleted` names the folder in the rare case that another program had a file of it open.
- **Of several processes that import to one path at once, one succeeds.** The others get an `IOException`, and find a whole database there.
- **An import refuses to start where a journal lies that a deleted database left**, `app-2.db-wal` or `app-2.db-journal`: SQLite would read it into the new database.
  Move it away. It also refuses a name that SQLite gives a file beside the other database, such as `app.db-wal`.

**What comes**: every domain's rows, each under the id it had, so a reference your data holds still leads to its entry. For memory that is the text,
metadata (your sources), grade, subjects, links, validity and corrections, and how well each entry was remembered. An id that was removed is not
handed out again. Text the old version had forgotten, but left in the empty pages of its file, does not come.

**What stays behind** is in `Left`, with the reason:

| Left | Why |
|---|---|
| jobs that had not finished | in both databases they could run twice. Let the old version finish or cancel them, or enqueue them again |
| the response cache, and what workers and running calls held | a cache fills again, and the others belonged to the old process |
| your application's own tables in the same file | Lyntai does not know them. Copy them yourself |
| rows that point at an entry already gone | nothing could read them |

**What comes and still needs you:**

- **Which of two old facts holds.** 3.5.3 could not say that one entry replaces another. If your application noted it in a link or in metadata, that
  note comes as you wrote it, and **both facts still read as current** until you write the newer one with `Supersedes`
  ([how](memory.md#say-when-a-fact-held-and-what-it-replaced)).
- **Vectors come as the old version's model made them.** Where the model changed, and for every `Model2Vec` one unless you keep its old rules
  (`CHANGELOG.md`, **D367** and **D374**), run `ReindexAsync` for each task of an engine. `ISemanticMemory` has no such call: forget and remember its texts again.
- **Links the engine drew take today's names** (`similar` is `resembles`, `subject` is `shares-subject`), so an application that used one of those two
  names for links of its own finds them renamed too. A link with no name keeps none, since nothing says whether a recall drew it or you did.

**An old file where a new one belongs is refused** by `UseSqliteStorage` and `MigrateUp` with a message that names this import, and is left as it was. One that holds no
data is simply used. A factory of your own is not checked, because Lyntai runs no migration there.

**Other backends need no import.**

- **PostgreSQL**: restore a dump of the old database into a new one and point `UsePostgresStorage` at that. It is brought up to date on
  startup, links included, and the old one is not touched. Pointed at the old one, it upgrades that in place.
- **Files**: a folder an earlier version wrote is opened as it is. Copy it first if you want to go back. Its links keep their old names, and a
  recall follows them all the same.

**What this was tried on**: databases of invented data that 3.0.2, 3.4.0 and 3.5.3 wrote, and two unreleased builds since. A test keeps the 3.5.3 one. An application's maintainer
also imported a copy of a real database, which an unreleased build since 3.5.3 wrote, on Windows, and reports every entry and link the same afterwards. PostgreSQL and
files were each tried once, from 3.5.3, with invented data and without vectors. Nothing older than 3.0.2 was tried, and no real database that 3.5.3 itself wrote.

## Structured output

```csharp
var reply = await llm.CompleteJsonAsync(new TextRequest
{
    Messages = [TextMessage.User("Summarize as JSON.")],
    JsonSchema = """{"type":"object","properties":{"summary":{"type":"string"}}}""",
});
// reply.Verdict == Ok guarantees reply.Text parses as a single JSON object
// (tolerant extraction from prose/fences; a trailing comma or stray comment is repaired in CODE,
//  so only what code cannot fix costs a retry — a truncated object — else Failed. Design §6.)
```

**Not every backend holds the model to the schema.** The HTTP and Ollama backends send it on the wire; a CLI
receives it as prompt text and LLamaSharp drops it, so a fallback onto one still parses but was never
constrained. Set `RequireNativeSupport = true` on the request and the router skips any candidate whose
`ProviderCapabilities` do not declare `SupportsStructuredOutput` — or, for a request carrying `Tools`, native
tool calls — and answers `Unsupported`, naming each skipped candidate, when none can (**D205**). Unset, every
candidate is asked, as before.

## Governance: response cache, usage budget, rate limit

Three opt-in layers on the single front door, so the tool loop, orchestrator and scorers all pass through
them:

```csharp
services.AddLyntai(cfg => cfg
    .AddOpenAiProvider(apiKey: "…", model: "gpt-4o-mini")
    .UseDefaultCandidates("openai")                         // needed once a second text backend is registered
    .AddResponseCache(c => c.Ttl = TimeSpan.FromHours(6))   // defaults: 1h TTL, 1000 entries
    .AddUsageBudget(b =>
    {
        b.MaxTokens = 5_000_000;                            // every consumer together, input + output
        b.ReserveTokens = 20_000;                           // held per call while it runs: the most one call can use
        b.PerConsumer["scoring"] = new(MaxTokens: 500_000); // a tighter cap for one consumer
    })
    .AddRateLimit(r =>
    {
        r.PermitsPerSecond = 10;
        r.Burst = 20;                                       // allow a burst after idle
        r.PerConsumer["scoring"] = new(PermitsPerSecond: 2);
    }));
```

- **The cache** is keyed by a stable hash of the output-determining request fields and the model the call
  resolves to — `Consumer` itself excluded, so two consumers issuing the same request to the same model share a
  hit; a live route, or a client's candidate list when a candidate pins a model, joins the key — and holds only
  clean `Ok`, non-streaming completions without native tools. The live route is read once per call and the reply
  comes from that same read, so a route changed mid-call moves the NEXT call. A client with no provider the route
  names answers from its own candidates and stores nothing: those calls run uncached until the route fits. **When consumers are tenants, set
  `c.PartitionByConsumer = true`**: each consumer then gets its own entries, on every backend (`docs/DECISIONS.md`
  **D208**).
- **The budget** refuses a completion over a cap with `Verdict == Refused`, calling no provider. The ceiling
  is **soft** by default: the call that crosses a cap still runs, and so does every call already in flight.
  `IUsageTracker.TotalAsync()` and `ResetAsync()` read and reset spend at runtime. [Which cap can bind, and how
  to make it hard](#which-cap-binds-and-how-hard) is below.
- **The rate limit** is a token bucket: over the rate a call waits briefly for a permit, then is refused with
  `RateLimited`. Register your own `IRateLimiter` for a limiter shared across processes.

**A reply's `Usage` is what the backend reported it billed, whatever the verdict**: a failed reply or an `Error`
chunk carries it when the provider read one, the router's answer adds every candidate it moved on from, and a cache
hit carries none. So the budget, a tool loop's total and a trace step each count a call once, failures included.
An embed's or a rerank's `Usage` is its own attempt's, and the budget records every attempt behind it.

**A call that ends with no answer is still billed for what was reported.** Cancel it, or stop reading its stream, and the
budget records one call for the attempts before it and whatever the last backend had stated by then. A backend that had
stated nothing adds nothing: Lyntai does not estimate. If the ledger itself fails at that moment, the failure is logged
and you still get your cancellation; on an answered call it throws. **An unreported cost is null on the reply but adds 0 to a total**: `UsageTotals.CostUsd` and
`RunTrace.TotalCostUsd` are the least that was spent.

They compose **cache outermost, rate-limit innermost**, so a cached hit spends nothing. `UseSqliteResponseCache()`
and `UseSqliteUsageTracking()` (or their Postgres twins) persist the cache and spend across restarts, or register
your own `IResponseCache` / `IUsageTracker` for a shared store. **The same wallet reaches embeds and reranks**
(`docs/DECISIONS.md` **D163**), and the library stamps its own traffic: memory's embeds, semantic recalls and
scoring verification bill to `"memory"`, the tool selector's embeds to `"agent"`, so `b.PerConsumer["memory"]`
fences memory spend, and a reached cap degrades a recall through its fail-open paths rather than failing it.

### Which cap binds, and how hard

**A cap counts only what the backend reports, and Lyntai never prices tokens itself.** `MaxCostUsd` over a backend
that states no cost is never reached, however much is spent:

| Backend | What Lyntai reads from it | Cap that can bind |
|---|---|---|
| OpenAI, Azure OpenAI, OpenRouter, llama.cpp, Ollama, any `AddHttpProvider` endpoint, the `codex` CLI | tokens | `MaxTokens` |
| the `claude` CLI | tokens and a dollar figure | `MaxTokens`, `MaxCostUsd` |
| embeds and reranks over HTTP | prompt tokens, where the server states them | `MaxTokens` |
| in-process models (LLamaSharp, ONNX, `model2vec`) | nothing | none; use the rate limit |
| `AddBridgeProvider` | what your delegate puts in `Usage` | whichever you fill in |

To cap dollars on a token-only backend, divide your budget by the price of its dearer token (usually output) and set
the result as `MaxTokens`.

**`ReserveTokens` makes the token cap hard, and `ReserveCostUsd` does the same for a backend that states a cost**
(`docs/DECISIONS.md` **D206**). Each call holds that much before it runs and is admitted only if spend, every call in
flight and its own hold fit. When it ends, however it ends, the hold becomes what the call reported. So:

- **Hold the most one call can use**: the prompt, the reply, and every retry and fallback behind that call. A call that
  uses more passes the cap by the difference. `TextRequest.MaxTokens` bounds the reply on a backend that honours it.
- **Keep the hold below the smallest cap.** A consumer capped at 10,000 with a 20,000 hold is refused on its first call,
  and any cap starts refusing up to one hold early.
- **`ReserveCostUsd` over a token-only backend adds nothing**: the hold is released and 0 is recorded.
- A tracker of your own must implement `IReservingUsageTracker`, as every shipped one does, or the check stays soft.

**What the budget covers.** The in-memory ledger is one process's and starts at zero on a restart; a SQL tracker keeps
it, and a shared one covers every process that uses it. The budget is not a period: call `ResetAsync()` when yours
begins. **An `IAgentSession` or a kept agent run is outside it**: the agent makes its own model calls, so a spent cap
does not stop a session, and its tokens reach the ledger only if you record its `UsageFinal`:

<!-- compile-given: IUsageTracker tracker; UsageFinal final; -->
```csharp
// the front door now counts what the session used; a running session is still not stopped
await tracker.RecordAsync("agent-session", new ProviderUsage(final.InputTokens, final.OutputTokens));
```

### Layers of your own, and persistence

**A layer of your own goes on the same chain:** `AddFrontDoorDecorator(order, (sp, inner) => …)` folds PII
redaction, request logging or a bespoke cache in beside the built-ins — higher `order` = further out, with
the built-ins at 5 (rate limit) / 10 (budget) / 20 (cache) / 30 (call tracing). Reach for it *instead of* pre-registering an
`ITextClient`: one registered before `AddLyntai` makes it throw when a decorator is configured, and one registered
inside the callback or after it discards every front-door decorator with no error at all. Taking an order another
decorator already holds — a built-in's included — throws at composition, naming the slot and both
registrations. **Derive the layer from `DelegatingTextClient`**, which forwards `GetCapabilitiesAsync`; a
layer answering null there puts every tool loop above it on the prompt path.

**Persisting a governance store needs `StorageFeature.Governance`** (the default `StorageFeature.All`
includes it): the SQL response cache, usage tracking and SQLite vector store reject a feature subset without
it at `AddLyntai`, wherever Lyntai runs the migrations.

## Named memory engines

`IMemoryStore`, `ISemanticMemory` and `ICuratedMemoryStore` are each a single unnamed service. A memory
**engine** is a named memory system; several coexist and resolve by name, the way `IHttpClientFactory`
resolves clients (**D39**).

```csharp
services.AddLyntai(cfg => cfg
    .UseSqliteStorage("app.db")
    .AddMemory());        // one working engine named "default": the chat reads from it and remembers into it
```

That is the whole of the common case. For more than one, or for a blend, declare members:

```csharp
services.AddLyntai(cfg => cfg
    .UseSqliteStorage("app.db")
    .AddMemoryEngine("chat",    e => e.UseLexical().UseSemantic().FanOutWrites().Budget(1500))
    .AddMemoryEngine("project", e => e
        .UseCurated("glossary").ReserveCharacters(1200)   // authoritative — exact, never decays
        .UseLexical()                           // associative — recalled context
        .Budget(3000))
    .UseMemoryComposer("chat"));                // the engine the chat reads from and remembers into

var memory = sp.GetRequiredService<IMemoryEngineFactory>();
await memory.Get("project").RememberAsync(new MemoryWrite("proj", "code", "prefers terse commits"));
var recall = await memory.Get("project").RecallAsync(new MemoryQuery("proj", "code", "commits"));
// recall.Ran says which tiers actually ran, so an empty tier differs from an absent one
```

A blend **is** an engine, and its members are addressable too (`Get("project/glossary")`). **A write goes to
ONE member by default**, the first that can hold its grade — right for `project` above, wrong for `chat`, whose
members both hold associative material, hence `FanOutWrites()` (**D85**). Curated members are
*authoritative*: never decayed or shortened, holding a **reserved** slice of the budget in their own labelled
prompt section. A member no write can reach is reported at startup (`MemoryEngineBuilder.StrictWiring()`
makes that a failure).

## Graph memory — forgetting, relinking, and a cheap first load

`UseGraph()` is a memory engine shaped more like recall than like a log. Entries **decay** unless they get
used, **connect** to whatever was recalled beside them, and come back as one-line **headlines** that expand
on demand — so a session opens on a small index instead of paying for the whole store on every turn.

```csharp
services.AddLyntai(cfg => cfg
    .UseInMemoryStorage()
    .AddMemoryEngine("project", e => e.UseGraph()));

var memory = sp.GetRequiredService<IMemoryEngineFactory>().Get("project/graph");
await memory.RememberAsync(new MemoryWrite("proj", "code",
    "The build gate is node devtools/dev.mjs verify."));

var recall = await memory.RecallAsync(new MemoryQuery("proj", "code", "gate"));
// headlines only — Content is null until you ask for it
foreach (var hit in recall.Items)
    Console.WriteLine($"{hit.Headline}  →{hit.Degree}  r={hit.Retrievability:F2}");

var detail = await ((IExpandableMemory)memory).ExpandAsync(recall.Items[0].Reference);
// full content of that entry, plus its neighbours' headlines
```

A **walk** repeats that pair — recall, expand what looked worth it, then whatever *that* turned up (**D100**,
**D102**) — and your `break` is the stop condition:

```csharp
await foreach (var step in engine.WalkAsync(new MemoryQuery("proj", "code", "gate", Limit: 20)))
{
    Console.WriteLine($"step {step.Number}: {step.NewItems.Count} new, {step.UpgradedCount} upgraded");
    if (step.Items.Count >= 30) break;   // you decide how far to go
}
```

`step.Items` is everything held so far; an entry held as a headline is **upgraded** in place when a later step
expands it. The graph engine decays by interference rather than the clock (**D40**), and decay buries rather
than deletes: an entry is hidden because something outranks it, never because it crossed a threshold, and stays
reachable directly or through a neighbour (**D41**). It reserves slots for an `Authoritative` entry (**D56**),
and takes its ranking and forgetting curve as seams; `DsrRetrievability` is the only shipped curve (**D49**).

Entries returned together get linked, so a later recall spreads through those links to material it never
literally matched. Graph memory persists in memory, on SQLite and Postgres, and in files. `docs/memory.md` is
the full guide: configuration, the model-backed steps with their measured costs, and what surprises.

## Semantic memory

For meaning-based recall, bring an embedding model and use `ISemanticMemory`: facts are recalled by cosine
similarity. An embedding model is its own backend — `Produces` says so, and that field picks the route — so a
server hosting a chat model too is registered twice, under two ids:

```csharp
services.AddLyntai(cfg => cfg
    .AddHttpProvider("local-chat", o =>
    {
        o.BaseUrl = "http://localhost:11434";
        o.Model = "llama3.1";
    })
    .AddHttpProvider("local-embed", o =>
    {
        o.BaseUrl = "http://localhost:11434";     // same server, different backend
        o.Model = "nomic-embed-text";
        o.Produces = ProviderKinds.Vector;        // an embedder: an Ollama root embeds on /api/embed
    })
    .AddSemanticMemory());                        // states the intent — see below
    // …or bring your own: .AddProvider(_ => myBackend, declares)  // an IModelProvider that implements IVectorProvider

var memory = sp.GetRequiredService<ISemanticMemory>();
await memory.RememberAsync(taskKey: "support", scope: "faq", "You can cancel your subscription anytime.");
var hits = await memory.RecallAsync("support", "faq", query: "how do I stop paying?", k: 5);
// hits ranked by similarity, each with a Content + cosine Score
```

Vector work ROUTES over every backend that produces vectors, so two of them are failover (**D151**/**D152**).
`AddSemanticMemory()` states the intent, turning a missing backend into a startup failure; a backend added
through `AddProvider(_ => backend, declares)` must **pass that second argument**, because a factory cannot be
inspected before it runs. Vectors live in a swappable `IVectorStore`: in memory by default,
`UseSqliteVectorStore()` in SQLite, `UsePostgresVectorStore()` in **pgvector** (SQL-side top-k), or your own.
All three shipped stores read a stored vector back by id (`IReadableVectorStore.GetAsync`, bit-identical), and a
search narrows to ids you keep yourself with `SearchAsync(collection, query, k, new VectorSearchFilter { Ids = … })`
(`docs/DECISIONS.md` **D194**). After changing the embedding model, a graph memory engine re-embeds in place with
`ReindexAsync` (`docs/memory.md` §9).

Registering an embedder also upgrades the **chat orchestration**: the default composer blends the keyword store
and semantic memory — keyword hits first, then semantic ones, deduped — and writes each exchange to both, so a
later turn recalls earlier ones by meaning as well as by keyword.

## Observability

Lyntai emits OpenTelemetry GenAI-convention telemetry — the schema `Microsoft.Extensions.AI`'s
`OpenTelemetryChatClient` uses — and nothing is emitted unless you subscribe:

<!-- compile-skip: the wiring is on OpenTelemetry's own TracerProviderBuilder/MeterProviderBuilder. No
     compile-given can declare them: this library takes no OpenTelemetry dependency (it emits over
     System.Diagnostics), so the types are not in the compilation at all. -->
```csharp
tracerProviderBuilder.AddSource(LyntaiDiagnostics.ActivitySourceName);        // "Lyntai.Inference" spans
meterProviderBuilder.AddMeter(LyntaiDiagnostics.MeterName);                   // duration, token usage,
                                                                              // time_to_first_chunk

// the agentic subsystems (tool loop, durable jobs, guards) emit on a second source/meter:
tracerProviderBuilder.AddSource(LyntaiDiagnostics.AgentActivitySourceName);   // "Lyntai.Agents" spans
meterProviderBuilder.AddMeter(LyntaiDiagnostics.AgentMeterName);              // tool/job/guard, cache and refusal counters
```

`chat {model}` spans carry `gen_ai.system` (provider id), `gen_ai.request.model`, token usage and
`error.type` (the verdict), one per provider attempt. Each sits under the call's own `lyntai.call` span — opened
by every text front door and by the generic router, tagged `lyntai.consumer`, `lyntai.call.operation` and
`error.type` when the caller got a failure — so a fallback reads as one call with two attempts, and a cache hit as a
call with none (`docs/DECISIONS.md` **D207**). No span records the request or reply text. A `tool_loop` span nests
one `execute_tool {name}` span per call. `ITraceService`
is separate and **app-driven**: a durable, queryable run history you record yourself (`Begin(sessionId, mode)`,
`recorder.Record(step)`) into the wired `ITraceStore`.

**`AddTextCallTracing()` records one for you**: a step per front-door call — consumer, usage, duration, verdict,
requested model — then the registered scorers `TextCallTracingOptions.Scorers` selects, the deterministic ones by
default, saved under the trace's session id (`docs/DECISIONS.md` **D193**). `requested-model` is what the request
asked for; the model each attempt was sent is `gen_ai.request.model` on its `chat` span, joined by
`RunTrace.TraceId`. A step's numbers are 0 when nobody reported them, and its `Detail` then says `usage=unreported`
or `cost=unreported`. Each call is a trace of its own unless it runs
inside `using (TextCallTracing.Into(recorder))`, which puts a run of calls on your recorder and saves each call's
scores under `{SessionId}#{n}`, `n` counting that recorder's calls from 0 across every scope you give it to. Cached and streamed calls are traced, a scorer's own model call never is, and the
reply's text is stored only with `RecordText`. Tracing never fails a call, but it runs on the call's path: the
reply waits for the step and the scores, so a slow store or an opted-in LLM scorer adds to every traced call.

## Bring your own resources

Lyntai defines the interfaces; your app owns the resource lifecycle wherever that matters.

<!-- compile-skip: a tour of BYO seams. compile-given was measured and rejected here: IProcessRunner
     alone is two required eight-parameter methods beside five optional members, and with MyCustomProvider (IModelProvider, four members) and a
     connection factory the context runs past 26 lines for a 16-line sample — a whole program, not a few
     declarations. -->
```csharp
services.AddLyntai(cfg =>
{
    // Provider presets (or the generic AddHttpProvider, or your own IModelProvider):
    cfg.AddOpenAiProvider(apiKey, model: "gpt-4o-mini");
    cfg.AddLlamaProvider(model: "gemma-3-4b");      // llama.cpp llama-server, :8080
    cfg.AddOllamaProvider(model: "llama3.2:3b");
    cfg.AddProvider(_ => new MyCustomProvider());          // BYO IModelProvider

    // BYO HttpClient — your configured client (Polly, auth handlers, proxy, a named client):
    cfg.AddOpenRouterProvider(apiKey,
        httpClient: sp => sp.GetRequiredService<IHttpClientFactory>().CreateClient("resilient"));

    // BYO DB connection + schema ownership:
    cfg.UseSqliteStorage(myConnectionFactory);             // you own connection lifecycle
    cfg.UsePostgresStorage(connString, SchemaMigration.None);  // you own the schema (no Lyntai migrations)
});

// BYO process execution — control how the claude CLI is spawned (sandbox, custom shell, remote):
services.AddSingleton<IProcessRunner>(new MySandboxedProcessRunner());
```

Owning the schema means running Lyntai's migrations yourself (`MigrationRunnerService.MigrateUp` /
`MigrateUpAsync`; an older SQLite database is [imported](#coming-from-an-earlier-version-a-new-database) first). Anything you register wins over Lyntai's default (the defaults use `TryAdd`), and every
storage domain is an interface you can implement wholesale. A BYO `IProcessRunner` owes `StreamBytesAsync`
only if a provider of yours reads a child's raw bytes through it, which none of the shipped ones does; its
default refuses rather than decoding binary as text (**D165**).

**The interfaces the library itself decorates.** A BYO implementation of one of these can end up wrapped by
a class the library ships, and a BYO decorator joins a chain beside them. A decorator forwards every member
to the instance it wraps; where a member can go unanswered, its own documentation says what to return, under
**Implementing it**. A member added to one of these takes no default body (**D67**), so a decorator that
misses it fails to compile instead of silently running a default, unless the default is only slower (**D99**).
The two default bodies named below, `IDbConnectionFactory.OpenAsync` and `IVectorStore`'s filtered
`SearchAsync`, fall back correctly, only more slowly. `DecoratedInterfaceTests` holds this table to the tree: a newly
decorated interface fails the tests until it is listed here, and so does a row nothing decorates any more.

<!-- decorated-interfaces:begin -->
| interface | decorated by | what a decorator owes it |
| --- | --- | --- |
| `ITextClient` | `DelegatingTextClient` (derive from it), `BudgetedTextClient`, `CachingTextClient`, `RateLimitedTextClient`, `GuardedTextClient`, `RefusalScreeningTextClient` | every member, `GetCapabilitiesAsync` included |
| `IAgentSession` | `RetryingAgentSession` (`AddAgentRetry`), `RecordingAgentSession` | `StreamAsync`, forwarding the options as given or with a resumed turn's prompt and token, and `ContinuesTurn` set on a resumed turn (**D349**) |
| `IConversationStore` | `EnrichingConversationStore` | every member |
| `IDbConnectionFactory` | `LazyMigratingConnectionFactory` | `Open`, and `OpenAsync`, whose default loses the inner factory's async open |
| `IMemoryEngine` | `CompositeMemoryEngine`, over its members | every member |
| `IMemoryAgePolicy` | `BurstDampenedAgePolicy` | every member; `Kind` says when not to forward |
| `IMemoryRankingPolicy` | `CompositeRankingPolicy`, over two | `Rank` |
| `IMemoryRetrievabilityPolicy` | `ModulatedRetrievability` | every member; `Provenance`, `CandidateCutoff` and `DerivedGrade` say how |
| `IMemoryView` | the blend's view of one task, over its members' views (`IViewableMemory.ViewOf` on a blend) | every member; an expansion goes to the one view whose engines include the reference's |
| `IVectorStore` | the vector-space guard `UseVectorSpace` composes (**D199**) | every member, the filtered `SearchAsync` included, whose default ranks the whole collection; and the optional halves the store has, never one it lacks |
<!-- decorated-interfaces:end -->

## Backend self-maintenance: version · upgrade · pinned install · auth

`ProbeAsync` is on `IModelProvider` itself (**D127**), so *every* backend answers "is this usable right now?"
without running a completion. Three **optional** capabilities — `IProviderUpdater`,
`IProviderVersionInstaller`, `IProviderAuth` — are discovered by pattern-matching, and all **fail safe**: an
absent, stalled or erroring backend is reported, never thrown (your own cancellation excepted). An HTTP backend answers by ASKING its server
— one GET of its model listing (`/v1/models`, Ollama's `/api/tags`), which generates nothing — so a setup
screen's "test connection" learns whether the server is reachable, whether it accepts the key, and what it
serves (`probe.Models`). A server with no listing route is reachable, and a configured model it does not list
is reported in `probe.Detail` rather than as down, since llama-server serves whatever is loaded.

```csharp
foreach (var provider in serviceProvider.GetServices<IModelProvider>())
{
    var probe = await provider.ProbeAsync(ct);   // NO completion is run: no tokens, no model call
    Console.WriteLine(probe.Available
        ? $"{provider.Id} {probe.Version} {probe.Model ?? "(model unknown until a turn runs)"}"
        : $"{provider.Id} unavailable — {probe.Detail}");

    // the backend's OWN updater, when it ships one — gate it behind a user action, it installs software
    if (probe.Available && provider is IProviderUpdater updater)
    {
        var result = await updater.UpdateAsync(ct);
        Console.WriteLine(result.Updated
            ? $"updated {result.FromVersion} → {result.ToVersion}"
            : result.Detail);                        // "up to date", or why it failed
    }
}
```

`ClaudeCliProvider` implements all three: `IProviderAuth.StatusAsync` answers "signed in, and as whom?" as a
VALUE, `LoginAsync` drives the backend's own login, and `IProviderVersionInstaller.InstallAsync` pins a
known-good version. `codex` cannot install a *named* version, so `CodexCliProvider` does not claim to.
`Model` is null against today's claude CLI, which has no turn-free way to report it; read the model a turn
used from `AgentStreamEvent.UsageFinal.Model`. **Nothing is guessed**: a CLI reads an unknown token as a
*prompt* and spends a turn on it, so every maintenance question is a flag or a documented subcommand, and a
free-form value the backend does not recognize is refused. Lyntai drives the tooling a backend ships and
never stores credentials or downloads a backend (`docs/DECISIONS.md` D20).

## CLI backends: `claude`, `codex`, or your own (`CliProviderEngine` + an `ICliBackend`)

```csharp
services.AddLyntai(cfg => cfg
    .AddClaudeCliProvider()                       // the authenticated `claude` CLI
    .AddCodexCliProvider()                        // the authenticated OpenAI `codex` CLI
    .UseDefaultCandidates("claude-cli", "codex-cli"));   // one falls over to the other
```

**Portable installs.** If your app ships its own copy of a CLI, pass the path — and, where the backend has
one, that install's own home directory, so it never touches the machine-wide install's state:

<!-- compile-given: string portableHome;
     string bundledClaudePath; -->
```csharp
cfg.AddCodexCliProvider(
    command: Path.Combine(AppContext.BaseDirectory, "tools", "codex.exe"),
    environment: new Dictionary<string, string?> { ["CODEX_HOME"] = portableHome });

cfg.AddClaudeCliProvider(command: bundledClaudePath);   // …and the same value for AddClaudeCliAgentSession
```

`IsAvailable` then checks the file is actually *there*, so a missing copy is skipped by the router rather than
discovered as a failed turn.

**A one-shot claude call's own flags, by consumer.** The library's own model seams call under their consumers —
`"memory"` for annotation and verification, `"scoring"` for the LLM scorers — so a configured backend says how each
consumer's completions are spawned: the request's `Consumer` entry, then `"default"`, then the plain argv.
`AskUserQuestion` is always denied, and a `DisallowedTools` list adds to it. `Tools` is the allow-list instead: the
only built-in tools the call has, so a tool a later CLI adds is never granted by omission, and `[]` leaves none.
Deny by default and list the consumers that need tools, as the tool host's map does below:

```csharp
cfg.AddClaudeCliProvider(new ClaudeCliBackend
{
    CompletionByConsumer = new Dictionary<string, ClaudeCompletionOptions>
    {
        ["default"] = new() { Tools = [] },   // memory, scoring and every unlisted consumer: no built-in tool
        ["study"] = new() { DisallowedTools = ["PowerShell", "Monitor"] },   // the CLI's set, less a shell
    },
});
```

`Tools` governs the CLI's BUILT-IN tools only: a hosted call's MCP tools still reach it, and which of yours a consumer
is handed is `McpToolHostOptions.ToolsByConsumer`'s to say, so denying by default takes `[]` in both maps.

`SettingSources` and `StrictMcpConfig` scope what a call LOADS: `[]` loads no settings source — no project
`CLAUDE.md`, even one in a parent directory, which the CLI walks up to — and strict MCP config starts no server from a
project `.mcp.json`. `ClaudeAgentOptions` takes the same pair for an agent run. `SettingsPath` hands a call a command-line settings file, which
outranks the project and local scopes — the way to put a setting on every call, one-shot and agent alike. The CLI
applies only the last `--settings` it is given, so a call a tool host serves gets this file merged into the host's
allow-list rather than a second flag.

**Writing your own.** The rules every CLI-agent backend must get right — no shell, a neutral working
directory, an *inactivity* clock, verdicts from the shared classifier, empty output as a failure, exactly one
terminal stream chunk — live once, in `CliProviderEngine`, and a new CLI supplies only its vocabulary:

<!-- compile-given: static class MyWireFormat { public static CliOutputEvent Read(string line) => CliOutputEvent.Ignored; } -->
```csharp
public sealed class MyCliBackend : CliBackendBase
{
    public override string Id => "my-cli";
    public override string DefaultCommand => "mycli";
    public override IReadOnlyList<string> CommandEnvironmentVariables => ["LYNTAI_PROVIDER_CMD", "MYCLI_CMD"];
    // `toolHostArgs` point the CLI at Lyntai's MCP host: place them where it reads options, never after a positional
    public override IReadOnlyList<string> BuildCompletionArgs(TextRequest r, IReadOnlyList<string> toolHostArgs) =>
        ["exec", "--json", .. toolHostArgs];
    public override CliOutputEvent ParseLine(string line) =>   // → Content / Result / Failure / Ignored
        MyWireFormat.Read(line);

    // claim an optional capability ONLY where the real binary has it — the base claims none by default
    public override IReadOnlyList<string>? UpdateArgs => ["update"];
}
```

…plus a provider of forwarding members that composes the engine with it (`ClaudeCliProvider` is exactly that);
the rules are `.agents/knowledge/extending-lyntai.md` §Add an LLM provider.

## When your users own the backend configuration (`Lyntai.Inference`)

If an **end user** owns backend configuration — settings that change at any moment, several configurations
of one backend live at once — hand `ITextRouterFactory` a `ProviderKey` per configuration and a way to build
each backend. `UseProviderPool()` (the default) reuses a backend while its
key is unchanged, `UseTransientProviders()` builds one per call and keeps none, and **cooldown and
admission are keyed on the configuration, not the backend id**, so one tenant's rate limit never benches another's
(`docs/DECISIONS.md` D30):

<!-- compile-skip: per-tenant pseudo-code over the reader's own settings service and injected factory -->
```csharp
var cfg = await _settings.ForTenantAsync(tenantId, ct);   // your source; Lyntai never asks where it lives

var key = ProviderKey.For(cfg.Id)
    .With("baseUrl", cfg.BaseUrl).With("model", cfg.Model)
    .WithSecret("apiKey", cfg.ApiKey)                      // hashed into the key, never retained
    .Build();

var router = _routers.For([new(key, () => new HttpModelProvider(cfg.Id,            // ITextRouterFactory, injected
    new HttpModelOptions { BaseUrl = cfg.BaseUrl, Model = cfg.Model, ApiKey = cfg.ApiKey },
    () => _httpClients.CreateClient("tenants"), _options))]);
var reply = await router.CompleteAsync(candidates, request, ct);
```

Name every contribution to the key, and include the values the backend resolves at run time as well as the ones the
user typed: a path that appears when a download finishes changes the backend though no saved setting changed. A
replaced entry is **retired**, not disposed, so a call in flight finishes normally.

**The routers a factory builds carry no governance** — the budget, cache, rate limit and refusal screening live on
the composed `ITextClient`. When the text providers themselves are what users edit, `UseTextProviderRegistry()`
instead lets the DEFAULT client route over them: `ITextProviderRegistry.Register(new(key, create))`, `Unregister(id)` and
`SetDefaultCandidates(…)` take effect on the next call, and everything folded onto that client governs them. The
provider is built at `Register`, so a mistake fails there. A named client keeps the providers it was composed
with (`docs/DECISIONS.md` **D193**).

## Bridging a backend Lyntai has no provider for (`AddBridgeProvider`)

`AddHttpProvider` reaches any endpoint speaking OpenAI's schema, and `AddOllamaProvider` Ollama's native one.
Two `HttpModelOptions` cover a host that departs from the schema's conventions, each null by default and then
sending today's bytes: `AppendVersionSegment` (`false` uses `BaseUrl` verbatim, for a version in a middle segment
such as `…/v1beta/openai`; `true` always appends `/v1`; either beats the Azure rule) and `MaxTokensField` (the member
the cap travels in, such as `max_completion_tokens`, which OpenAI's reasoning models are believed, from their
documentation and not by a run here, to require). Neither moves an Ollama server root, which composes the native
provider. For anything else — its own wire format, an in-house service, an SDK you already use — **a bridge is a
lambda**, and the library takes no dependency on whatever you wrapped:

<!-- compile-given: static class Vendor { public static System.Threading.Tasks.Task<string> AskAsync(string prompt, System.Threading.CancellationToken ct) => System.Threading.Tasks.Task.FromResult(""); } -->
```csharp
services.AddLyntai(cfg => cfg
    .AddBridgeProvider("vendor", async (req, ct) =>
    {
        try
        {
            var text = await Vendor.AskAsync(req.Messages[^1].Content, ct);
            return new TextResponse(text, ProviderVerdict.Ok);
        }
        catch (HttpRequestException ex)
        {
            // a VERDICT, not a throw — it is what lets the router advance to the next candidate
            return new TextResponse("", ProviderVerdict.Failed, Detail: ex.Message);
        }
    })
    .UseDefaultCandidates("vendor"));
```

From there it is a backend like any other, **the provider timeout included**: `LyntaiOptions.ProviderTimeout`
(or the request's own) bounds a completion as a whole and a stream by inactivity, answers `Timeout` so the
router advances, and abandons a delegate that ignores its token. **Return a verdict rather than throwing**: a
throw is classified conservatively, while a verdict says what happened
(`ProviderVerdictClassifier.FromHttpFailure(status, body, hasCredentials)` maps a response for you). For an
`IChatClient` in particular, [`docs/extensions-ai.md`](extensions-ai.md) has the whole mapping. **A bridge declares only what you hand it a delegate for**: omit
`stream` and no router asks it to stream, and pass `capabilities` to declare more than the defaults — tool
calls, a model list, declared limits. **A bridge answers text only**, and `AddBridgeProvider` throws for a
`capabilities.Produces` other than text: an embedder or reranker of your own is an `IModelProvider` that implements `IVectorProvider` or
`IScoreProvider`, registered with `AddProvider(_ => backend, declares)`.

## Local in-process inference (`Lyntai.Providers.LlamaSharp`)

Run a GGUF model in-process via LLamaSharp — no network, no key, no subprocess. Reference the
`LLamaSharp.Backend.*` that matches your hardware alongside `Lyntai.Providers.LlamaSharp`:

```xml
<PackageReference Include="Lyntai.Providers.LlamaSharp" />             <!-- version: the current release -->
<PackageReference Include="LLamaSharp.Backend.Cpu" Version="0.30.0" />  <!-- or .Cuda12 / .Vulkan / .Metal -->
```

```csharp
services.AddLyntai(cfg =>
{
    cfg.AddLlamaSharpProvider("models/Phi-3-mini-4k-instruct-q4.gguf", o =>
    {
        o.GpuLayerCount = 0;      // 0 = CPU; raise to offload layers to the GPU
        o.ContextSize = 4096;     // null = the model's own trained maximum
    });
    cfg.UseDefaultCandidates("llamasharp");   // the registration default id
});
```

The model loads lazily and generations are serialized; as just another `IModelProvider` it fits anywhere in
a candidate list — a hosted model first, `"llamasharp"` as an offline backstop.

## Tool-calling (`Lyntai.Agents`)

Give the model tools and let it work in a loop. `IToolLoop` runs over the `ITextClient` front door, so
it works with **any** provider (CLI, HTTP, bridged, local) — no native tool-calling required.

```csharp
services.AddLyntai(cfg =>
{
    cfg.AddClaudeCliProvider().UseDefaultCandidates("claude-cli");

    // a tool from a class (DI-injectable) or inline from a delegate:
    cfg.AddTool(_ => new FunctionTool(
        name: "get_weather",
        invoke: (argsJson, ct) => Task.FromResult("""{"tempC":21,"sky":"clear"}"""),
        description: "Current weather for a city",
        parametersJsonSchema: """{"type":"object","properties":{"city":{"type":"string"}},"required":["city"]}"""));
});

// inject IToolLoop:
var result = await toolLoop.RunAsync(new TextRequest
{
    Messages = [TextMessage.User("What should I wear in Paris today?")],
});
Console.WriteLine(result.Answer);          // the model's final answer after any tool round-trips
foreach (var step in result.Steps)         // every tool call it made, for tracing
    Console.WriteLine($"{step.Tool}({step.ArgumentsJson}) -> {step.Result}");
```

The loop runs up to `ToolLoopMaxIterations` (default 8) and a native turn runs at most `ToolLoopMaxCallsPerTurn` calls (default 32; the rest
answer `error: not run`), using **native** function-calling where the backend
that would serve has it and a **prompt protocol** over the text contract elsewhere — same `ITool`s either way.
An unknown or throwing tool becomes a recoverable `error: …` observation; a refusal or all-providers-down
verdict surfaces on `result.Verdict`.

**Approving a call before it runs.** An `IToolApprover` sees every tool call — its tool name, its arguments,
the request's `Consumer` and, on the native path, the model's call id — before the tool runs, on the native
path, the prompt protocol and the hosted MCP endpoint below alike. Register one with
`cfg.AddToolApprover<WritesOnlyForStudy>()`; every registered approver must approve, in registration order.
A refusal does not end the run: the model receives `error: tool call refused by approval: <reason>` as the
call's result and carries on. An approver that throws refuses the call (`docs/DECISIONS.md` D210).

```csharp
public sealed class WritesOnlyForStudy : IToolApprover
{
    public Task<ToolApprovalResult> ApproveAsync(ToolApprovalRequest call, CancellationToken ct = default) =>
        Task.FromResult(call.ToolName.StartsWith("write_", StringComparison.Ordinal) && call.Consumer != "study"
            ? ToolApprovalResult.Deny("writing files is open only to the study assistant")
            : ToolApprovalResult.Approve);
}
```

**MCP tools** (`Lyntai.Tools.Mcp`) — point the loop at a Model Context Protocol server and its tools
become `ITool`s. Your app owns the MCP connection; Lyntai adapts:

```csharp
await using var mcp = await McpClient.CreateAsync(new StdioClientTransport(new()
{
    Command = "npx", Arguments = ["-y", "@modelcontextprotocol/server-everything"], Name = "everything",
}));
var mcpTools = await McpToolset.FromClientAsync(mcp);   // list + adapt the server's tools
services.AddLyntai(b => b.AddClaudeCliProvider().AddMcpTools(mcpTools).UseDefaultCandidates("claude-cli"));
```

A tool's answer reaches the model as text: an image, an audio clip or a binary blob is a line naming its kind,
media type and size. **To show the model the images too**, adapt with
`FromClientAsync(mcp, new McpToolsetOptions { MaxImageBytes = … })`: each image block at or under the cap then
also travels as an attachment, which the tool loop hands the model on one user turn after the turn's tool results
(a vision-capable backend shows it, a text-only one or a CLI drops it). The line stays either way, so a model that
is not shown the picture is still told of it; an image over the cap, or one that does not decode, is the line
alone, and audio and blobs are always lines. A guard that rewrites an observation withholds its images, since it
read only the text. Your own tool can do the same by implementing `IAttachmentTool`.

**Showing a person what an MCP tool returned** — its title, its flags, its files, and whether it really failed. List
the tools yourself and adapt that listing; `OnResult` then hands your app each answer whole, from the same call the
model reads, so nothing is listed twice and no tool runs twice for its file:

<!-- compile-given: McpClient mcp; TextRequest request; static class Screen { public static void Tool(string name, string? title, bool? destructive) { } public static void Answer(string? callId, McpToolResult? answer) { } } -->
```csharp
var listed = await mcp.ListToolsAsync();                 // the one listing, yours to show
foreach (var tool in listed)
    Screen.Tool(tool.Name, tool.Title, tool.ProtocolTool.Annotations?.DestructiveHint);

var answers = new AsyncLocal<List<McpToolResult>?>();    // each run's own, however many runs are going
services.AddLyntai(b => b.AddClaudeCliProvider().UseDefaultCandidates("claude-cli")
    .AddMcpTools(McpToolset.FromTools(listed, new McpToolsetOptions { OnResult = a => answers.Value?.Add(a) })));

// per run, on the injected IToolLoop:
var mine = new List<McpToolResult>();
answers.Value = mine;
await foreach (var e in toolLoop.StreamAsync(request))
{
    if (e is ToolCall) mine.Clear();                     // a run makes its calls one at a time
    if (e is ToolResult result) Screen.Answer(result.CallId, mine.SingleOrDefault());
}
```

- **A real failure** is `answer.Result.IsError == true`. The stream's own `ToolResult.IsError` reads the text's `error:`
  prefix, so it is also set for a tool whose ordinary answer starts that way.
- **The files** are in `answer.Result.Content`: `ImageContentBlock`, `AudioContentBlock` and an `EmbeddedResourceBlock` holding
  `BlobResourceContents`, each with its `DecodedData`. The model still reads the line naming each, and sees an image only under
  `MaxImageBytes`. Nothing is stored: a file lives as long as you keep it.
- **No answer** (`null` here) means the server gave none: arguments that were not a JSON object, a protocol error, a
  timeout, or a call a guard or an approver stopped. The stream's `ToolResult` says why.
- **A guard has not read it.** `OnResult` runs before the guards see the result, so what one withholds from the model is still here.
- **Set the `AsyncLocal` in the method that reads the stream**, never inside a `yield return` iterator of your own around it:
  what an iterator sets is gone once it resumes, and every answer after that is lost without an error. There, give each run
  its own tools, which asks the server nothing: a `ToolLoop` over
  `new ToolRegistry(McpToolset.FromTools(listed, new McpToolsetOptions { OnResult = mine.Add }))`, passing it your guards and approvers.

**Hosting your tools for a CLI agent** — the reverse direction. A CLI running its own agent loop reaches
custom tools only over MCP, so this hosts your `ITool`s as a localhost-only MCP server for the length of each
CLI call and passes the CLI the flags that point it there:

```csharp
services.AddLyntai(b => b
    .AddClaudeCliProvider()
    .AddTool(_ => new FunctionTool("get_weather", (a, ct) => Task.FromResult("""{"tempC":21}"""), "Current weather"))
    .AddMcpToolHost(new ClaudeCliMcpConnector())   // hosts the tools over MCP for the CLI
    .UseDefaultCandidates("claude-cli"));
// var reply = await llm.CompleteAsync(...);  → the CLI calls get_weather and answers
```

**Per call, by consumer.** `McpToolHostOptions.ToolsByConsumer` says which tools a spawn hosts, resolved as
`TimeoutByConsumer` is: the request's `Consumer` entry, then the `"default"` entry, then every registered tool. An
empty list hosts none and starts no host — the fast plain call — and names host only those tools. **Set a map
even if only your own calls use tools:** the library's model seams spawn the CLI under THEIR consumers —
`"memory"` for memory annotation and verification, `"scoring"` for the LLM scorers — so with no map each of those
calls hosts every registered tool and starts a host for it, while an annotation prompt carries stored content
your users wrote. Deny by default, and list the consumers that need tools; a claude backend's own `"default"` entry
with `Tools = []` (above) keeps the CLI's built-in tools from those calls too:

```csharp
services.AddLyntai(b => b
    .AddClaudeCliProvider()
    .AddTool(_ => new FunctionTool("read_file", (a, ct) => Task.FromResult("…"), "Read a project file"))
    .AddMcpToolHost(new ClaudeCliMcpConnector(), o =>
    {
        o.ToolsByConsumer["default"] = [];            // memory, scoring and every unlisted consumer: no tools, no host
        o.ToolsByConsumer["study"] = ["read_file"];   // only this consumer's calls host read_file
    }));
```

A provisioner of your own sees the call through `ProvisionAsync(CliToolRequest, ct)` (`docs/DECISIONS.md` D190).

**Which** CLI connects and **how** it is told to is an `IMcpCliConnector` (flag names plus config-file
shapes), so another CLI is one small class (`.agents/knowledge/extending-lyntai.md` §Add a CLI tool-hosting
connector), registered keyed on its `ProviderId` beside the others. The loopback `HttpListener` it runs
during each call is a deliberate, scoped exception to Lyntai's otherwise host-free design.

## Image, video, audio and 3D: through a tool or MCP

**Lyntai generates no media.** 3.5.3 is the last version with the `Lyntai.Generation` package and the media types in
`Lyntai.Core` (`docs/DECISIONS.md` **D422**).

- **An application that uses them stays on the version it runs**, and pins every Lyntai package to it:
  `Lyntai.Generation` does not work beside a newer `Lyntai.Core`. Its guide is in that version's tag on GitHub.
- **A new project gives the agent a tool.** A service with an MCP server needs only its connection; anything else is
  one `ITool` over the client you already have. The loop, a CLI agent and an approver treat it like any other tool:

<!-- compile-given: static class Studio { public static System.Threading.Tasks.Task<string> RenderAsync(string argumentsJson, System.Threading.CancellationToken ct) => System.Threading.Tasks.Task.FromResult(""); } -->
```csharp
await using var studio = await McpClient.CreateAsync(new StdioClientTransport(new() { Command = "studio-mcp" }));
var studioTools = await McpToolset.FromClientAsync(studio);      // a service that has an MCP server

services.AddLyntai(b => b
    .AddClaudeCliProvider()
    .AddMcpTools(studioTools)
    .AddTool(_ => new FunctionTool("draw_scene",                 // or a client of your own
        (argumentsJson, ct) => Studio.RenderAsync(argumentsJson, ct),
        "Draw a scene and answer where the picture was saved"))
    .UseDefaultCandidates("claude-cli"));
```

- **Something that takes minutes is a durable job.** The tool enqueues it and answers with the job's id; the handler
  submits once, checkpoints the service's own id, and answers `JobOutcome.Poll(delay)` until it is ready.
- **Its cost is your application's to record.** `IIdempotentUsageTracker.RecordOnceAsync` records a spend once per key,
  so a job that is reclaimed does not count the same bill twice.

A picture as **input** to a model is unchanged: `TextMessage.UserWithImage`.

## CLI-agent session vs `IToolLoop` (`IAgentSession`)

When the external agent drives its OWN tool loop out-of-process (the `claude` or `codex` CLI), use
`IAgentSession`: observe its transcript (`AgentStreamEvent`), gate it read-only (plan) or write (execute) with
`AgentToolPolicy`, and resume it across a human confirmation gate with its `ResumeToken` — live through
`StreamAsync`, or folded to a result through `RunAsync(onEvent)`. Choose `IToolLoop` instead when you supply
the tools and want Lyntai to call them.

Registering each door, a turn's stream and its failures, accounts and their sign-in, the protocol and HTTP doors,
retries, account pools and the usage reading are [`docs/agent-sessions.md`](agent-sessions.md).

## Durable jobs (`Lyntai.Jobs`)

Long, multi-step work that survives restarts: a runner claims a job, your handler checkpoints, and a job whose
worker crashed is reclaimed and **resumed from its checkpoint**. Your app owns the pump:

<!-- compile-skip: a handler declaration and its wiring statements in one fence — a block is wrapped at one scope -->
```csharp
sealed class SummarizeHandler : IJobHandler
{
    public string Type => "summarize";
    public async Task<JobOutcome> HandleAsync(JobContext ctx, CancellationToken ct)
    {
        if (ctx.Checkpoint is null) { /* step 1 … */ await ctx.SaveCheckpointAsync("fetched", ct); }
        /* step 2 (skipped-ahead on resume) … */
        return JobOutcome.Complete;   // or Retry(delay) / Fail(reason) / Poll(delay)
    }
}

services.AddLyntai(cfg => cfg
    .UseSqliteStorage("jobs.db")                 // durable — Postgres/InMemory also supported
    .AddJobHandler<SummarizeHandler>()
    .Configure(o => { o.Jobs.LaneConcurrency["summarize"] = 4; o.Jobs.MaxConcurrency = 8; }));

await queue.EnqueueAsync("summarize", "summarize", payloadJson);
await runner.RunAsync(ct);   // in your IHostedService — claims across lanes and runs them in parallel
```

A lane absent from `LaneConcurrency` runs one job at a time (`DefaultLaneConcurrency`, 1), and both limits are per
process; `GlobalMaxConcurrency` caps every process sharing the store. Run several `IJobRunner` instances, in one
process or many, and the atomic claim gives each job to exactly one. Delivery is at-least-once, so a handler must be idempotent from its checkpoint. Higher priority runs first
within a lane, and a job that exhausts its retries lands in the dead-letter queue (`JobStatus.Dead`). A runner claims
by lane, not by type, and fails a job whose type it has no handler for (`JobStatus.Failed`, which nothing retries), so
in a rolling deploy keep a new type on a lane the older workers do not claim (`LaneConcurrency` 0 there) or replay
the Failed jobs once every worker has the handler:

<!-- compile-given: string payloadJson;
     Guid jobId; -->
```csharp
await queue.EnqueueAsync("summarize", "summarize", payloadJson, priority: 10); // jumps the lane
foreach (var dead in await queue.ListDeadAsync())    // inspect what gave up
    await queue.ReplayAsync(dead.Id);                // requeue it (attempts reset)
await queue.CancelAsync(jobId);   // cancels a Pending or Paused job; requests cancellation of a Running one
```

Cancelling a running job is cooperative, through the handler's `CancellationToken`. **Recurring schedules**
enqueue on an interval or a cron, the next run persisted so the cadence survives restarts:

```csharp
cfg.AddJobSchedule("nightly-report", lane: "reports", type: "report", payload: "{}", every: TimeSpan.FromHours(24));
cfg.AddCronSchedule("weekday-9am", lane: "reports", type: "report", payload: "{}", cron: "0 9 * * 1-5"); // or a cron (UTC)
await scheduler.RunAsync(ct);   // in your IHostedService, alongside runner.RunAsync
```

**Schedules your users author** go in an `IJobScheduleStore`, which the scheduler lists on every tick after the
registered ones; a changed cron or interval re-anchors rather than firing at the old slot. **Status a UI
localizes** is a `JobMessage`: its `Text` is what any reader shows, and its `Code` and `Arguments` are what a
translation looks up and fills in:

<!-- compile-given: IJobScheduleStore schedules;
     JobContext ctx; -->
```csharp
cfg.AddJobScheduleStore();   // kept in the key-value store — any storage backend
await schedules.SetAsync(new JobSchedule("user-42-digest", "reports", "digest", "{}", Cron: "0 18 * * *"));
await schedules.RemoveAsync("user-42-digest");

await ctx.ReportStageAsync(3, 10, new JobMessage("Copying 3 of 10")
{
    Code = "copy.progress",
    Arguments = new Dictionary<string, string> { ["done"] = "3", ["total"] = "10" },
});
```

## Guards, orchestration, secrets, vision

- **Guards** (`Lyntai.Guards`) — `IGuard`s inspect requests and responses and answer Allow/Block/Replace;
  `AddGuard<T>()` registers them, `GuardedTextClient` gates any completion, and the chat orchestrator applies them
  as gates. The tool loop and the hosted MCP endpoint put each tool call and each observation through them too.
  **A stream is gated on its request only.** Text a host reads as it streams (`GuardedTextClient.StreamAsync`,
  `ToolLoop.StreamAsync`'s `TextDelta`) reaches it before any response guard could see the whole of it, so a host
  with an output guard that streams to a user must gate the assembled text itself, or call the non-streaming door.
  A guard that refuses a tool call inside the loop ends the turn `Refused` with its reason in `Detail`;
  `ChatResult.Blocked` is the input and output gates alone.
- **Two-gate chat** (`IChatOrchestrator`) — one call runs: input gate → memory recall → model → output gate →
  remember. Recall and remember run only when the `ChatTurn` carries a `TaskKey` (remember also needs `Remember`,
  on by default), and the model goes through the tool loop only when `UseTools` (on by default) is set and a tool
  is registered; else it is one plain completion. A batteries-included, guarded chat entry point.
- **Secret vault** (`Lyntai.Secrets`) — `AddSecretVault(key)` gives an `ISecretVault` encrypted at rest
  (AES-256-GCM, your key) over your storage backend, or in memory when none is registered. `AddEnvelopeSecretVault(machineProtector)` instead uses a
  Lyntai-generated key sealed to the host and backed by a one-time recovery key (`GenerateMasterKeyAsync()`,
  then `RecoverAsync(key)` on migration); on Windows, `AddDpapiSecretVault()` (`Lyntai.Secrets.Dpapi`) seals
  it with DPAPI. Over a store with the insert-if-absent capability (`IConditionalKeyValueStore`, which every
  shipped store has), two processes generating at once agree on one master key and the other throws; over a BYO
  store without it, generate from one process.
  **Each secret is bound to its name**, so a blob copied over another name in the store fails to decrypt there
  rather than slipping past an access policy that gates by name. A secret written before binding still reads; to
  close that gap, run `RebindAsync()` once on the vault (`KeyValueSecretVault` or `EnvelopeSecretVault`) while
  nothing else writes it, then register with `refuseUnboundSecrets: true`. **A build that predates binding cannot
  read a bound secret**: once a store has been written, do not roll back or run an older build over it. The
  plaintext vault binds nothing.
- **Vision** — `TextMessage.UserWithImage(text, bytes, "image/png")` (or `UserWithImageUrl`) goes to the
  OpenAI-shaped backends as image content and to Ollama-native (`AddOllamaProvider`) as `/api/chat`'s `images`
  array. A URL-only attachment cannot travel on the Ollama-native path, which has no URL form: it is logged
  as undeliverable, never fetched for you — send bytes, or use Ollama's `/v1` surface via `AddHttpProvider`.
