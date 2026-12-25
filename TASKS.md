# Lyntai (灵台) — Active Task Backlog

> **This file holds OPEN tasks only** — the live backlog. Completed work is not left here: once a task is
> fully done (committed + verified), its entry is **moved to [`docs/task-archive.md`](docs/task-archive.md)**
> (the completed-task record) rather than checked off in place. See the lifecycle rule
> `.claude/rules/task-lifecycle.md`. `CHANGELOG.md` remains the release-facing log; the archive is the
> per-task record (why/how). The design contract is `docs/2026-07-17-lyntai-design.md`; the forward
> sequence is `docs/ROADMAP.md`.

**Goal:** a NuGet-packable, DI-first .NET 10 library — an LLM provider abstraction (routing + fallback
across CLI / HTTP / lambda-bridged providers), pluggable storage (SQLite / Postgres / in-memory / file system), and the
LLM-ops layer (prompt registry, scoring, traces, memory). `AddLyntai(...)` and go.

---

<!-- open-items:begin — GENERATED. Edit the per-item `item:` markers, never this table. -->

## Open items — 18 across 11 Parts: 12 startable, 5 blocked, 1 watch

_Generated from the per-item `<!-- item: … -->` markers by `node devtools/dev.mjs check-backlog --write`._
_Edit a marker, never this table — `verify` fails the moment the two disagree._

| line | Part | item | state | waiting on |
| ---: | ---: | --- | --- | --- |
| 104 | 75 | Decide what an aggregator's in-band `code` means | blocked · env+data | two or three real aggregators to measure an in-band code against; re-checke… |
| 131 | 99 | `verify`'s test step intermittently fails EXACTLY 9 tests, and once aborted… | watch · data | the same nine tests to recur — the fix is unconfirmed as the cure, and a gr… |
| 212 | 417 | MC8 — run the wrong-end instrument on an adjudicated corpus, with a bar wri… | blocked · decision+data | two reviewers' independent labels on a sample of the pairs, and a bar a per… |
| 235 | 481 | A rejected limit is never cleared inside a turn | blocked · data | a capture of the CLI sending a rejected rate_limit_event and then an allowe… |
| 246 | 485 | How long a quiet Codex step runs is unmeasured | blocked · env | a `codex exec --json` allowed to run a command: re-checked 2026-11-15, the … |
| 257 | 518 | AG50 — a kept run on `codex-acp` and dsh (A-LQ19) | blocked · data | dsh: Daoris recording the frames of a dsh sitting it launches with its own … |
| 259 | 518 | AG53 — the replay echo that would tell a word folded into a running CLI tur… | startable |  |
| 271 | 538 | Measure the engine's own read before and after | startable |  |
| 277 | 538 | Measure each default-off option on and off | startable |  |
| 288 | 541 | D4: an instrument for the divergent read | startable |  |
| 301 | 560 | One agent session, from start to close | startable |  |
| 303 | 560 | Memory across a restart, whole | startable |  |
| 306 | 560 | The two together, across a crash | startable |  |
| 310 | 560 | A change of agent, whole | startable |  |
| 317 | 560 | More requests while an agent is at work | startable |  |
| 321 | 560 | The embedded assistant in an application nobody here knows, from packages a… | startable |  |
| 328 | 561 | Import an earlier version's database into a new one | startable |  |
| 338 | 559 | Compare what a new agent gets right with each of five hand-overs | startable |  |

<!-- open-items:end -->

---

## Active backlog

_**The archive is where closed work lives** — `docs/task-archive.md`, one Part per task, with why and how;
this file does not summarize it. `CHANGELOG.md` is the release-facing log, and everything before 3.0 is
history rather than context (`repo-mechanics.md`)._

**What is open is the TABLE at the head of this file, and it is GENERATED.** Every checkbox carries an
`<!-- item: state=… kind=… needs="…" -->` marker; `node devtools/dev.mjs check-backlog --write` rebuilds the
table from those markers and `verify` fails while the two disagree, so the roster and the items can no
longer drift apart. Edit the marker, never the table — the COUNT lives there and nowhere else, so this
sentence names no number — **nor a Part**, the same rot one step out: it named Part 102 as "most of what is
startable" until Part 103 opened bigger. **The accumulation that hid these is GATED, not watched for**:
`check-backlog` fails a `## Part` holding no open checkbox.

**Re-checking an `env` item asks whether the artifact is OBTAINABLE, not whether it is installed** —
`task-lifecycle.md` §A blocked item, which two re-checks here got wrong before a reader did.
**An `env` blocker also EXPIRES
SILENTLY** — Part 65 read "this machine holds exactly one chat model" for two weeks while three sat on
disk, every one already used by other measurements here. Nothing fails when an environment GROWS, so
nothing announces it; **re-check every `env` item before concluding there is no work.**
**A REFUTATION is the fifth route an item arrives by, and the most reliable**: disproving the obvious answer
names the next candidate, which is how Part 217 arrived narrowed to one signal of three. The others are a
ruling, a captured failure, and a design REVIEW — the only one schedulable on purpose, and the only one
that has twice filled a whole Part in one pass (Part 179, then Part 221) where every other route yields
ones and twos. `decision-only` was invented for GEN6 and earns its keep whenever a SWEEP declines to answer
a question rather than settle it by momentum — a rename nobody examined decides something invisibly. That
sentence is hand-written on purpose: the banner it replaces advertised finished work **four** times.

**Where things stand is NOT summarized here, deliberately.** `docs/memory-measurements.md` §5 is the measurement record,
`docs/task-archive.md` holds one Part per closed task, `docs/DECISIONS.md` holds what was decided and why,
and `docs/FIXES.md` holds per-incident fixes. A copy of any of those goes stale the moment the original is
amended, which is why this section stopped carrying one on 2026-09-10.

_**Why this section is short, and the discipline that keeps it short.** It reached 478 lines carrying ZERO
open checkboxes — five stacked `HANDOVER` blocks and a running tally of what had closed, for 17 open items
in a 1308-line file. `task-lifecycle.md` already forbade exactly that ("never let the backlog SUMMARIZE the
archive"), and the section had even documented deleting a 49-line tally for that reason on 2026-09-03 —
then regrew a 19-line one in its place. **A rule that keeps being violated is a missing gate**, so
`check-backlog` now bounds this section; see `devtools/scripts/check-backlog.mjs`. The content was not lost:
the handovers describe Parts 143–176, which is where they live._

**BLOCKED IS PER ITEM, never per Part** — which is why the state lives on the checkbox rather than in a
roster of Parts. A blocked item names its blocker's KIND as well — `tree`/`env`/`decision`/`data` — because
each is refuted by looking somewhere different, and the rest of that discipline is `task-lifecycle.md`'s. `watch` and `decision-only` exist because a checkbox can express neither, and both
were being counted as startable work.

---


## Part 75 — what the pre-3.0 review deferred, and why (2026-08-15)

_Opened by `docs/task-archive.md` **Part 74**. Each of these was found, verified and deliberately NOT fixed
in that pass — and every one was startable, which is why the banner stopped claiming otherwise while they
were open. All have now closed (archive Parts 76, 78–81 and 84) except the one below, whose blocker is not
a design question: it needs two or three real aggregators to measure against._

- [ ] **Decide what an aggregator's in-band `code` means.** `HttpBody.InBandError` deliberately reports <!-- item: state=blocked kind=env,data needs="two or three real aggregators to measure an in-band code against; re-checked 2026-11-15, no aggregator key on this machine and the owner keeps it blocked" -->
  only THAT an `error` member is present and what it says; it does not read a numeric `code` as an HTTP
  status, because that mapping is not measured across the gateways this provider serves. A 200 carrying
  `{"error":{"code":429}}` therefore classifies from the message text alone. Measuring two or three real
  aggregators would let the code lead, which is strictly better than text matching — but reading it
  unmeasured is the documented-not-measured trap GEN-VERIFY exists to correct.

## Part 99 — what the memory pass did NOT close (2026-08-26)

_Opened by `docs/task-archive.md` **Part 97**, which closed every other Phase-1 invariant of the memory
proposal. Named here rather than left implied, because a scorecard that reads as complete is how a gap stops
being looked for._

_It opened holding the two Phase-1 gaps. One of those (cross-tenant isolation) closed the same day as
**Part 100** and left a DECISION behind it; the flake below arrived from watching `verify` rather than from
the proposal. **Two items were left open here, both WATCH items** — the rest closed into the archive, and this line said "all
three are startable" until 2026-08-28, after two of them had gone. A third, also a WATCH item, joined them on
2026-10-28: the bridge's stream-timeout test and the chatty-child tests closed that day (`docs/task-archive.md` Parts 395
and 396) and the NFKC-linearity test, listed beside them, stayed. A fourth, the usage-process test last in this Part, joined
the same day. The second of the two, the `Dedup_race` item, closed on 2026-10-29 as `docs/task-archive.md` Part 409: a race in
the driver's pool, fixed in the factory._

_**The flake below is a WATCH item, not startable work, and the banner counted it as startable until 2026-08-28.** The
suspected cause is fixed AND pinned — `ProcessRunnerTests.A_FAILED_path_lookup_is_not_cached_so_one_transient_locator_failure_is_not_permanent`,
which carries a positive control so it cannot pass on an implementation that simply caches nothing. So
there is nothing here to code: what remains is evidence only recurrence can supply._

- [ ] **`verify`'s test step intermittently fails EXACTLY 9 tests, and once aborted mid-run.** Observed <!-- item: state=watch kind=data needs="the same nine tests to recur — the fix is unconfirmed as the cure, and a green run is not evidence" -->
  twice in roughly ten `verify` runs on 2026-08-26, and **not once in any standalone `node devtools/dev.mjs
  test`**, which passed every time including immediately before and after a failing `verify`. A third run
  ABORTED at 2088/2108 — a crash rather than a failure — and took 6m20s against the usual ~3m.
  <br>**CAPTURED on the third occurrence, and the names refute the obvious hypothesis.** The guess was
  Postgres — 9 is a plausible size for one Testcontainers fixture class, and it is the only part of the
  suite with an external dependency. **Not one of the nine is a Postgres test:**

  ```
  CortexIntegrationTests.Evaluate_persists_results_to_the_score_store
  CortexIntegrationTests.Llm_judge_scorer_returns_the_stub_verdict
  RouterEndToEndTests.Healthy_primary_cli_serves_and_http_is_never_called
  RouterEndToEndTests.Streaming_never_falls_back_after_the_first_token
  RouterEndToEndTests.Dead_host_cooldown_skips_then_retries_after_expiry
  AddClaudeCliProviderTests.Registered_provider_serves_through_the_router_by_id
  ClaudeCliProviderTests.Explicit_command_makes_the_provider_available
  CodexCliProviderTests.A_portable_install_is_wired_without_touching_the_process_environment
  ProcessRunnerTests.Resolve_command_path_finds_node_and_caches
  ```

  _(The second router test was renamed on 2026-11-08 to `A_healthy_primary_stream_is_served_and_the_fallback_is_never_touched`; it was captured under the name above.)_

  **Every one of them spawns a process or resolves a command on PATH**, and the whole set is explained by
  the last one failing: the CLI-provider and router-e2e tests all reach the deterministic provider-stub
  through `LYNTAI_PROVIDER_CMD`, which is `node`. If `ProcessRunner` cannot resolve `node`, all nine fall
  together — one cause, nine symptoms, and a constant count is exactly what that predicts.
  <br>**Why only under `verify`** is then the question worth asking: on 2026-08-26 its test step ran after
  `test-devtools`, a build and nine gates, `check-samples` spawning Roslyn over ~78 samples — heavy process
  churn. The cache in `ProcessRunner.ResolveCommandPath` was the first suspect, since a cache that memoizes a
  transient failure would produce precisely this: intermittent, all-or-nothing, and invisible to a standalone
  run that starts clean.
  <br>**RECURRED 2026-09-15, and ALONE — which narrows the hypothesis rather than confirming it.** One of
  the nine failed by itself under `verify`
  (`CodexCliProviderTests.A_portable_install_is_wired_without_touching_the_process_environment`,
  `Assert.True` on `IsAvailable`), passed 3/3 standalone immediately after, and the very next `verify` was
  green with the same tree. So the "one cause, nine symptoms, constant count" reading is too strong: a
  resolution can fail for ONE caller without taking the other eight, which an all-or-nothing PATH outage
  would not do. A per-entry cache race fits; a global `node`-not-on-PATH window does not.
  <br>**The count is therefore NOT the signature** — nine was one observation of it, not its shape, and a
  future single-test failure in this list is the same bug rather than a new one.
  <br>**Do not close this by observing a green run.** It was green 11 times out of 14, including twice
  consecutively while trying to reproduce it on purpose.
  <br>**A REAL BUG matching every symptom was found and fixed the same day** (`docs/FIXES.md`,
  `pitfalls.md`): `ProcessRunner.ResolveCommandPath` cached FAILED lookups into a process-wide static, so
  one transient `where.exe` failure made `node` unresolvable for the rest of the run — which fails exactly
  these nine at once and explains the constant count, the all-or-nothing shape, and why a standalone run
  that starts clean never saw it.
  <br>**This item stays OPEN, on purpose.** The mechanism fits every observation and the flake was never
  reproduced on demand, so the fix is unconfirmed as the CURE. **If the nine recur, this was not it** — and
  that is the only evidence that can close this. Watch for it; do not close it by observing green runs,
  which is what the line above already says and is now doubly true.

  <br>**A ONE-test flake was seen 2026-09-09** under `verify`, green on the standalone run immediately after
  and green on the next `verify`. It is recorded here rather than as a new item because it is the same
  SHAPE — intermittent, only under `verify`, unreproducible on demand — but it is NOT the nine, so it does
  not confirm or refute the `ProcessRunner` fix this item watches. The name was not captured; capture it if
  it recurs, which is the only thing that would make it actionable.
  <br>**2026-10-29: the SQLite pool race (`docs/FIXES.md`) does not explain this.** Seven of the nine open no SQLite store, and
  the two `CortexIntegrationTests` that do would fail with a transaction or disposed-handle error, where the one captured
  failure was `IsAvailable` false on a command that did not resolve. The item stays as it is.
  <br>**2026-11-07: tried to reproduce on demand, and could not.** 24 runs of the nine's classes alone and beside CPU load
  (twice as many busy node processes as cores), and the 106-test set around them under the same load, all green. The two
  timing flakes beside it WERE reproduced the same way and had causes in their own tests (`docs/FIXES.md`), so the load
  was real enough to fail something; it did not fail these. The item stays a watch, still waiting on the nine to recur.
  <br>**2026-11-28: a one-test flake CAPTURED by name**, not one of the nine:
  `AcpPermissionApproverTests.A_request_nobody_answers_is_refused_inside_the_window_and_a_late_answer_is_dropped` ended `Timeout`
  where `Ok` was expected, under a `verify` whose change touched only SQLite storage; its class passed 3/3 standalone right after.
  Its turn has a 4 s inactivity window and the agent half of it to act on the refusal, so its own timing is the first suspect.
  <br>**2026-12-23: one of the nine REPRODUCED, and a second cause fixed** (`docs/FIXES.md`):
  `AddClaudeCliProviderTests.Registered_provider_serves_through_the_router_by_id` failed in 4 of 21 runs of the Claude test classes, outside `verify`. The lookup read `where.exe`'s answer on a pool thread under a 2 s bound, so a full pool
  lost it for that one caller. It fits the 2026-09-15 single failure too, and not the nine at once. The item stays until whole `verify` runs have gone by without any of the nine.

## Part 417 — keeping an agent's memory current, after Daoris's requests LQ16 to LQ20 (2026-10-30)

_The study is `docs/memory-currency-study.md`, the rulings are **D239** and **D240**, and the synthesis that orders and
amends them is `docs/memory-currency-synthesis.md` (**D241**). MC8 is the one row still open; the others, MC1 to MC7 and MC9 to
MC12, are closed in `docs/task-archive.md`. Every member a row adds is
unreleased until a release carries it (**D70**, **D235**). **What a YES does to the library is each row's contract**;
**D242**'s MC11 (a caller's key and receipt), MC12 (the one-change supersession) and MC7 (the widened read-only view) are built (`docs/task-archive.md` Part 424, 425 and 426). MC3 is measured (`docs/task-archive.md` Part 440), and MC8's instrument states what a YES and a NO change, and a measured step pairs its arms
(`docs/memory-currency-synthesis.md` §5)._

- [ ] **MC8 — run the wrong-end instrument on an adjudicated corpus, with a bar written first** (lane `memory`; <!-- item: state=blocked kind=decision,data needs="two reviewers' independent labels on a sample of the pairs, and a bar a person writes and commits before the first model run" -->
  **D241**).
  **Not startable by a session alone:** the two things it waits on are a person's, never an agent's guess: **D241** asks the cases
  "independently adjudicated" and the bounds "written before the run", and a bar or a label an agent supplied itself would pre-register
  nothing. A session starts it the moment both exist.
  **The harness is built**: `node devtools/dev.mjs memory-end-proposal` (`MemoryEndProposalBench.cs`) ingests each `--haystack` question once, clones
  the database per arm (`SweepDb.Clone`) so one arm's reinforcement and links never reach another, counterbalances the arm order across questions,
  repeats the walk inside each clone, and prints four rates separately — a wrong end hiding a fact that still held, a missed replacement, an
  unaffected claim lost, a stale fact kept — beside lost current claims and lost historical evidence. Proposers: `none`, `first` and `oracle`
  (controls, model-free) and `model` (a chat model through `LYNTAI_LIVE_CHAT_URL`). `--adjudication` takes two reviewers' labels per pair and a
  disagreement abstains; `--bar` takes ceilings written before the run. **It withholds its verdict without both and promotes nothing.**
  **What remains**: two reviewers independently label a sample of the pairs (replaces / amends / unrelated), a bar is written and committed before
  the first model run, then one run per (model, corpus) pair. **What a YES does:** names that pair in `docs/memory.md` and
  `docs/memory-measurements.md` §5 as one whose proposal a host may confirm by review of a bounded claim pair; **a NO changes nothing** and is
  recorded as a refutation. **Stop rule.** The first actionable rate stops the instrument; no run is spent after it.

## Part 481 — what the 2026-11-08 review of the Claude door and the agent core found and did not fix yet

_Opened by `docs/task-archive.md` **Part 481**; its five startable rows closed in `docs/task-archive.md` **Part 482**, leaving the five that need a ruling. Two read-only reviews of what the earlier agent-layer review did not read — the Claude
stream-json door (`StreamJsonAgentReader`, `StreamJsonFailure`, `StreamJsonFields`) and the shared core with the Codex and HTTP
doors (`RetryingAgentSession`, the HTTP door and its chat engine, the transcript recorder) — each finding read against the code
before it was filed. Lanes `inference` and `platform`._

- [ ] **A rejected limit is never cleared inside a turn.** `StreamJsonAgentReader.NoteRateLimit` keeps `_rejectedLimit` once seen, so a later <!-- item: state=blocked kind=data needs="a capture of the CLI sending a rejected rate_limit_event and then an allowed one in one turn; re-checked 2026-11-15: Daoris holds 117 recorded frames and two real Claude 2.1.325 turns here added more, every one allowed, and no rejected frame" -->
  `allowed` frame does not clear it and an unrelated `is_error` result is classified `Limit`. Whether the CLI sends `allowed` after `rejected`
  in one turn is not shown by any capture here.
  **The rule a capture would select is written first:** the latest report per `rateLimitType` stands, so an `allowed` clears only a rejection of the
  same window; a capture with no such pair closes the row as unreachable.

## Part 485 — what the 2026-11-08 review of the Codex door and the process runner found and did not fix yet

_Opened by `docs/task-archive.md` **Part 483**: a read-only review of the Codex exec door and `ProcessRunner`, each finding read against the code before it
was filed. Three closed in that Part. What stays needs a measurement against a real `codex`. Lane `inference`._

- [ ] **How long a quiet Codex step runs is unmeasured.** The agent doors now arm `LyntaiOptions.AgentTimeout` (15 minutes) in place of two, but no real `codex exec --json` turn has been timed through a long `dotnet test`, <!-- item: state=blocked kind=env needs="a `codex exec --json` allowed to run a command: re-checked 2026-11-15, the account has room (three turns ran) but each refused its shell command, `sleep 120` through PowerShell and `ping` through cmd, under read-only and workspace-write with approval never: `Rejected: blocked by policy`; only the person can say whether a probe may relax the sandbox" -->
  so the figure is a steward's default, not a measurement, and a turn spends an account.
  **The question is narrower than "does 15 hold":** whether `codex exec --json` is silent for the whole of a command. One run of a step of known length
  answers it (`codex exec --json --sandbox read-only` asked to sleep 120 s, each line timestamped): no line between the command's `item.started` and
  `item.completed` means the window must cover the longest step, which only the host knows (`LyntaiOptions.AgentTimeout`); lines between mean
  15 minutes bounds true inactivity.

## Part 518 — what Daoris's third request to the agent layer left to build (A-LQ18, A-LQ19, A-LQ21 and A-LQ24's half)

_Opened by `docs/task-archive.md` **Part 518**, which built A-LQ20, A-LQ22, A-LQ23 and A-LQ24's statement (**D340** to **D343**) and answered the rest in `docs/agent-provider-daoris-study.md` §12. Every row below is one of Daoris's needs that rests on a record already read or on one Daoris has said it will send. Lanes `inference` and `platform`._

- [ ] **AG50 — a kept run on `codex-acp` and dsh (A-LQ19).** The study's `Unknown` cells (`docs/agent-provider-daoris-study.md` §11.1) for those two doors are Daoris's to fill from <!-- item: state=blocked kind=data needs="dsh: Daoris recording the frames of a dsh sitting it launches with its own key (checked 2026-11-15: every dsh session file Daoris launched holds a header line and no turn, a helper asked of dsh was answered by codex-acp, and the keyless probe is in `docs/agent-provider-daoris-study.md` §11.4); Codex: a kept run on `codex-acp`, whose account has room but whose headless commands are refused (the quiet-step row above)" -->
  records it is taking. Each cell moves only to what a record shows, and a record that shows a second prompt replacing the first leaves `queued-words` `Unsupported` for `codex-acp`.
- [ ] **AG53 — the replay echo that would tell a word folded into a running CLI turn from the next turn (re-opens `queued-words` on the Claude CLI door).** <!-- item: state=startable -->
  **Built** (2026-12-22, **D414**): the CLI run passes `--replay-user-messages`, takes a word on a busy run, and ends the earlier turn `folded` on an echo
  before its `result` or with its own `result` otherwise; `queued-words` is `Supported` for claude 2.1.325. `ClaudeCliAgentRunTests` passed with its six new tests on 2026-12-22; two of its older tests were changed after that (`docs/FIXES.md`), and the targeted run of 2026-12-23, that class and the process-timing tests together, passed: 32 tests in all, its raw log kept by whoever handed the work over and not in this repository.
  That run covers the inactivity-window fix in `ProcessRunner` too, whose exact interleaving no test holds (`docs/FIXES.md`). **What is left**: `node devtools/dev.mjs verify` whole, then this row moves to the archive. Not recorded, and so not relied on: two unechoed lines out at once, an interrupt with a line queued, and a live turn through the built run.

## Part 538 — one store read through lenses (2026-11-28)

_The owner's design for one graph store written once and read through named lenses — `lookup` (dumb, predictable,
unchanged by reading) and `wander` (associative, walking typed edges and saying how each item was reached) — with every
part replaceable. The design and its plan are untracked (`docs/superpowers/INDEX.md`, 2026-11-28 row); the build is
`docs/task-archive.md` Part 540. What is left is measuring it before any default moves. Lane `memory`._

- [ ] **Measure the engine's own read before and after.** `memory-sweep` and `memory-locomo` at `d866fb678` and at the tree <!-- item: state=startable -->
  after the lens work, paired by `bench-compare`. **Measured in full** (2026-12-24, `docs/memory-measurements.md` §5,
  `lens-before-after-locomo-n1536` and `lens-before-after-sweep-30-seeds`): no page and no score differs, so **D394** and **D384** stand. It also
  showed three SQLite reads that visited the whole task, fixed the same day (`docs/FIXES.md`). **Postgres's plans were read too** (2026-12-24,
  `postgres-memory-read-plans`): the same reads and four other kinds of statement could visit a whole task, engine or table, and are fixed with one
  migration (**D416**). **Left**: `node devtools/dev.mjs verify` whole on the tree that lands; then this row moves to the archive.
- [ ] **Measure each default-off option on and off.** Hub correction (**D396**), the hub limit (**D393**), a walk's <!-- item: state=startable -->
  kind shares and walked-edge strengthening (**D392**). **Measured in full** (2026-12-24, `docs/memory-measurements.md` §5,
  `locomo-hub-correction-n1536`, `locomo-hub-limits-n1536` and `divergent-options-locomo-n1531`): none is proposed on. The hub limits and kind
  shares lose answers and left the library for the bench (**D421**); the other two stay off. All of it holds at the values tried and in English, not beyond. **Left**: `verify` whole, as
  above; then this row moves to the archive.

## Part 541 — the lens work, finished for the next release (2026-11-29)

_The adopter's walk study asked for an instrument for the divergent read (D4, `local/requests/lyntai-divergent-walk.md`, untracked);
the review's minors and D2 closed as `docs/task-archive.md` Part 542. It runs with Part 538's measurements. Lane `memory`._

- [ ] **D4: an instrument for the divergent read.** First-page hit rate, mean cosine of what a walk reaches against the store's, <!-- item: state=startable -->
  overlap with a pure-cosine top k, new ground per entry walked and the share landing on hubs. What a result changes: whether `wander`'s
  defaults move, through Part 538's measurements. Built: `memory-divergent` (`MemoryDivergentBench`, its metrics and comparison in
  `DivergentReading.cs`, `DivergentComparison.cs` and `DivergentClaims.cs`). **Run for real, small** (2026-12-23, `docs/memory-measurements.md` §5): two slices of
  this repository's record on `all-MiniLM-L6-v2`, every arm seen doing what it is named for, and a repeat that changed no walk; the faults it showed are in
  `docs/FIXES.md`. **Run over LoCoMo** (2026-12-24, `divergent-wander-locomo-n1531`): ten conversations of 81 to 199 questions, which proposes no change to
  `wander`. **Left**: a person filling in the sheet `--read <n>` writes (what each entry brought), which the adopter asked for and no measure
  replaces, and `node devtools/dev.mjs verify` whole; then this row moves to the archive.

## Part 560 — the two paths an independent application follows, whole (2026-12-24)

_`docs/ROADMAP.md` §The order, step 2: the longer programs, with the log each has to show. Lane `docs`. `node devtools/dev.mjs verify` was green whole on the uncommitted tree of 2026-12-25, so a row whose only rest is the commit is done with it._

- [ ] **One agent session, from start to close.** The package consumer ran the guide with a stand-in in nine runs and <!-- item: state=startable -->
  with a signed-in agent (2026-12-25, `docs/agent-sessions.md`). **Left**: the commit.
- [ ] **Memory across a restart, whole.** **Built** (2026-12-25): `docs/memory.md` §Correct a fact, run by `consumer-smoke` as thirteen processes over <!-- item: state=startable -->
  one SQLite file. It found that a withdrawn text stayed readable in that file, which **D428** ends. **Left**: the commit; then
  this row moves to the archive.
- [ ] **The two together, across a crash.** **Built** (2026-12-25): `docs/agent-sessions.md` §Go on where another agent or process left off, run by <!-- item: state=startable -->
  `consumer-smoke`, each command a process of its own and some killed in the middle of a step, and `samples/Lyntai.EmbeddedAssistant` from the packages. It found
  that a step cut off left no trace in the sample (`docs/FIXES.md`) and that the Claude CLI's stated cost was dropped. A signed-in `claude` (Haiku), killed with the application in the middle of the
  `takeover` program's own tool, went on in the same conversation and sent nothing twice (2026-12-25). **Left**: the commit.
- [ ] **A change of agent, whole.** **Built** (2026-12-25, **D429**): one record, `SessionContextLog`, in place of the transcript, the brief and what the guide <!-- item: state=startable -->
  wrote by hand; the application's tools served to any agent (`IAgentToolServer`); the same program hands the work from `claude` to `codex` and back
  in `consumer-smoke`, on stand-ins, and the embedded recipe keeps its steps in the same record. **Since** (2026-12-25, **D431**): one turn holds the work at a time, a running one is
  asked to hand over, and an application's tool says what became of its own cut-off call. **Since** (2026-12-25, **D434**): the embedded recipe hands a matter to an agent and takes it back, in
  `consumer-smoke` on the `claude` and `codex` stand-ins, and with a signed-in `claude` 2.1.355 by hand, whose nine served calls were each joined with the application's own account. **Left**: a signed-in `codex`
  that takes work over and calls a served tool; and the commit. **Linux and PostgreSQL run** (2026-12-25, **D436**): the kept candidate on Ubuntu 24.04 over PostgreSQL 16.16 and over SQLite, with
  processes killed, crowded, left uncollected and cut off from the server, which found four faults of the holder (`docs/FIXES.md`).
- [ ] **More requests while an agent is at work.** **Built** (2026-12-25, **D432**): `SessionContextLog.AddRequestAsync`, `RequestsAsync` and `CloseRequestAsync`, and a turn with no words that <!-- item: state=startable -->
  takes one at a time; run by `consumer-smoke` in the `takeover` program, killed in the middle of one, on stand-ins. **Since** (2026-12-25, **D433**) the embedded recipe keeps every message so, and its console
  goes on after a kill. A signed-in `claude`, killed with the application in the middle of a message, went on with it after the restart (2026-12-25, in the recipe's words), and `consumer-smoke --paths` passed with the recipe as it
  now is. The same signed-in run in the words of `SessionContextLog.Open` answered what was posted after the kill (2026-12-25). **Left**: the commit.
- [ ] **The embedded assistant in an application nobody here knows, from packages alone.** **Built** (2026-12-25, **D435**): the recipe is copied and builds against the packages, its page has a whole <!-- item: state=startable -->
  program, and `consumer-smoke` installs and runs that as `embedded`; `consumer-smoke --candidate` keeps the packages it ran. What was done for a message is told whole, and before it is done again
  the person is told. By hand on packed packages with a signed-in `claude` (Haiku): asked for more while it worked, killed in the middle of a tool, handed on after one of three steps and given back, each
  thing done once. **Left**: the recipe of `samples/Lyntai.Companions` still names Core by a path into this repository; and the commit.

## Part 561 — an earlier version's database, imported into a new one (2026-12-25)

- [ ] **Import an earlier version's database into a new one.** **Built** (2026-12-25, **D430**): `SqliteDatabaseImport`, the refusal of an old file in place, and the `import` <!-- item: state=startable -->
  program in `consumer-smoke`, on databases that 3.0.2, 3.4.0, 3.5.3 and two builds since wrote, all invented. **Tried on a real one**
  (2026-12-25): an application's maintainer reports importing a read-only copy of an offline backup, written by an earlier unreleased build since 3.5.3, from a
  program of its own on .NET 10 and Windows, with the import that works in a folder of its own. It took 8.9 seconds and left nothing behind. The copy stayed byte for byte
  the backup, and the integrity and foreign-key checks passed. 3,688 entries, 13,007 links, 143 reviews and 15,339 metadata index rows were all the same, ids and metadata
  included, with the links compared under the names of **D387**. A lookup in a new process found 5 entries. **Not tried**: a real database that the released 3.5.3 wrote.
  **Left**: `node devtools/dev.mjs verify` whole. Lane `storage`.

## Part 559 — what a new agent knows after a hand-over (2026-12-25)

- [ ] **Compare what a new agent gets right with each of five hand-overs.** Use the same questions on a history <!-- item: state=startable -->
  written for the comparison. Set the bar before the run. Show mistakes and uncertainty separately, with calls, tokens and
  elapsed time for each stage. Check namesakes, corrections, exact words, who said them and repeated events. A scripted
  reader checks the instrument. A recommendation needs a fresh reader from a different maker and the evidence in
  `docs/ROADMAP.md` step 3. **Measured** on six synthetic histories and two vendors with three independent dreams
  (2026-12-25, `bench/Lyntai.Benchmarks/Handover/README.md`); its `brief` arm has other words since **D429**, which no reader has seen. **Built** the same day: a corpus of its own and a walk the
  reader directs, graded on the entries it names and counted in tokens. **Read by one vendor's
  reader**: `free` 35 of 36 right and shown, one dream 36 of 36 for 28% more memory tokens. **Left**: that reader on `none`, `lookup` and two more
  dreams, and a second vendor's on every arm (`walk-dream`, `walk-read`, `walk-grade`). A clear gain of `free` over `lookup` puts the three reads in the guides, and none leaves
  `lookup`. Lane `memory`.

## Retired — five Parts that outlived their open work (2026-09-16)

_Parts 109, 116, 128 and 178 held **295 lines and zero open checkboxes** between them: every line was a
"CLOSED as archive Part N" note, which is what `.claude/rules/task-lifecycle.md` forbids in as many words.
They are `docs/task-archive.md` **Parts 233–236** respectively, one per thread, each naming where its
halves landed and what it leaves standing. **Part 233, which filed the retirement, went with them** —
`docs/task-archive.md` **Part 238**, both items._

_**The rule is now a gate**: `check-backlog` fails a `## Part` heading holding no open checkbox, so this
cannot regrow unnoticed a third time. A heading that is not `## Part <n>` — this one — is invisible to it,
which is what lets a retirement leave a pointer behind without tripping the rule it just satisfied._

_**They are numbered 233–236 in the ARCHIVE and were 109/116/128/178 HERE** — the two files number
independently, so a Part keeps its backlog number until it closes and the archive allocates in LANDING
order. Name the file in every citation._

_**BL1 was filed saying all four numbers COLLIDE, and only one does.** `docs/task-archive.md` Part 178 is
an unrelated task (the cold-start measurement); 109, 116 and 128 are simply gaps there. The item's
conclusion survives its wrong premise — they could not keep their numbers anyway, because the archive
allocates in landing order rather than reserving a backlog number — but the reason is the ORDER, not a
clash. Recorded because the wrong version was repeated from the item into this note before anyone checked
it, which is the whole failure mode `check-links` cannot see: a `Part N` claim about a Part that does not
exist reads exactly like one about a Part that does._

---

## How to work a task (evergreen)

- **The rules are `AGENTS.md` §Before changing anything** (TDD, commit per task with approval), its §What
  this is (a general capability, never one consumer's shape) and `.claude/rules/task-lifecycle.md` (a finished
  task moves to `docs/task-archive.md`).
- **Add a new task as a checklist item** with an `id` and a short `file:line` where known, under a `## Part N — <theme>`
  heading. Move an item to the archive when it lands; never leave a `[x]` here.
- **Describe a change structurally in its commit message**: what moved and why, with no machine path or
  private name (the shared `sensitive-info` rule, which the pre-commit guard enforces).
- **Deviate from a task's suggested steps when the code disagrees** — the spec's *contract* (interfaces,
  semantics) is authoritative; a task's step list is a suggestion. Record real deviations in the commit
  message.
