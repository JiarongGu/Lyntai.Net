---
name: lyntai-computations
applies_when: another repository or a person reads a figure or status Lyntai produces — a call's verdict, whether it fell back, its cost, a budget refusal, a cache hit, a score aggregate, a job's state, a memory recall — and asks how it is derived
enforces: read each figure from the symbol that derives it; Lyntai reports a backend's cost, it never prices one
---

# The figures and statuses Lyntai derives, and where

**Each figure a consumer reads has one derivation in `Lyntai.Core`. Read it there — the XML doc on the
named symbol is the contract — rather than inferring it from behaviour.**

## Why

These are the numbers a consumer builds a dashboard, a bill or a retry on. A guess about them is wrong in
exactly the case that matters: a verdict read as "will retry", a cost read as Lyntai's own pricing, a
budget read as a hard ceiling.

## How to apply

| Figure or status | Derived from | Where |
|---|---|---|
| **Why a call ended** (`Ok`, `RateLimited`, `Refused`, `Failed`, `Timeout`, `ContextWindowExceeded`, `AuthFailed`, `Unsupported`, `NotConfigured`) | the backend's response, classified once | `ProviderVerdict` (`src/Lyntai.Core/Inference/ProviderVerdict.cs`); transport failures through `ProviderVerdictClassifier.FromHttpFailure` |
| **What the router does about a verdict** — advance, cool down, penalise, surface | a per-verdict action table; a verdict is never itself a promise of fallback | `RoutingPolicy` (`src/Lyntai.Core/Inference/RoutingPolicy.cs`), consumed by `TextRouter` and `ProviderRouter<,>` |
| **A host benched** (dead-host cooldown) | repeated `Failed`/`Timeout`, or one `RateLimited`/`AuthFailed`, keyed per provider (or provider + model under `CooldownScope.ProviderAndModel`) | `TextRouter`'s `deadHosts` parameter and `RoutingPolicy.CooldownScope` |
| **A call's cost** (`CostUsd`) | **what the backend reported**, when it reported anything; Lyntai holds no price table | `ProviderUsage` (`src/Lyntai.Core/Inference/ProviderUsage.cs`); `TextUsage` projects into it |
| **A budget refusal** | the accumulated `CostUsd` and input + output tokens, global and per consumer, checked BEFORE each call — a SOFT ceiling: the crossing call runs, the next is refused; consumer ids fold case. With `BudgetOptions.ReserveCostUsd`/`ReserveTokens` set over a tracker that can reserve, the check also counts every call in flight at its held amount (**D206**) | `BudgetOptions` (`src/Lyntai.Core/BudgetOptions.cs`), `BudgetGate` (`Inference/Budgeting/`), `IUsageTracker` |
| **A cache hit** | SHA-256 over the length-framed output-determining request fields (messages with their tool calls and attachments, the effective model, max tokens, temperature, JSON schema, the reasoning level, and `RequireNativeSupport` when set); `Consumer` is excluded, so two consumers share a hit — unless `CacheOptions.PartitionByConsumer` prefixes it with the lower-cased consumer (`ResponseCacheKey.ForConsumer`). A reply is stored only when it came from the live route or candidates its key was made from | `ResponseCacheKey` (`src/Lyntai.Core/Inference/Caching/IResponseCache.cs`) |
| **A run's total cost** | the sum of its trace steps' `CostUsd`, where a step whose backend reported no cost adds 0 — so the LEAST the run cost, never proof it was free; an `AddTextCallTracing` step says `cost=unreported` or `usage=unreported` in its `Detail` | `TotalCostUsd` (`src/Lyntai.Core/Cortex/TraceModels.cs`) |
| **A traced call's model** | the model the REQUEST asked for, as `requested-model=` in the step's `Detail`; a candidate's or a live route's model outranks it, and no reply says which model answered. The model each attempt was sent is `gen_ai.request.model` on its `chat` span, joined by `RunTrace.TraceId` | `TextCallTracing` (`src/Lyntai.Core/Inference/Tracing/`), `LyntaiDiagnostics` |
| **A scorer aggregate** | mean score and count per scorer across sessions; a re-score of a session replaces that scorer's row | `IScoreStore.AggregateAsync` / `SaveAsync` (`src/Lyntai.Core/Storage/IScoreStore.cs`); a score is `ScoreResult` (`Cortex/ScoreModels.cs`) |
| **A job's state** (`Pending`, `Running`, `Succeeded`, `Failed`, `Cancelled`, `Dead`, `Paused`) | the lease and the handler's outcome; `Dead` is retries exhausted and replayable, `Failed` is a declared permanent failure | `JobStatus` (`src/Lyntai.Core/Jobs/JobModels.cs`), `IJobStore` |
| **What a memory recall returns** | an n-shot walk over headlines, decayed by interference rather than a clock, burying rather than deleting | `docs/memory.md` (the contract, §4 How a recall actually works); figures in `docs/memory-measurements.md` §5 |

**Few providers report `CostUsd`.** `ProviderUsage` documents it as "what the backend said it cost, when it
said anything", so a budget capped on cost is only as complete as the providers in use. In the shipped
providers only the `claude` CLI backend does: it reads the wire's `total_cost_usd` (`ClaudeCli/StreamJsonParser.cs`).
An agent session's `SessionCost` event is apart from both: the protocol agent's own total for its session so far, in its own
currency, so the last one stands and a sum of them is wrong (`Acp/AcpAgentReader.cs`). No budget reads it.
The `codex` CLI, Ollama and OpenAI-shaped HTTP chat wires report tokens and leave it null. A BYO provider reports
what it puts in its own `TextUsage`.
