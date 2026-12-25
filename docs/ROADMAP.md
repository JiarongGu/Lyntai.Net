# Lyntai — Roadmap

> What Lyntai is for, what comes next and what each step has to show, then one line per shipped version and what
> is still open. The detail is `CHANGELOG.md`, the reasoning `docs/DECISIONS.md`; versioning and its one
> relaxation are **D16**, **D18** and **D70**. A per-version design record, where one exists, is indexed in
> `docs/superpowers/INDEX.md`.

## What Lyntai is for

Lyntai is a set of .NET packages an application composes as it needs. With them it owns what its agent runs on: the
**sessions**, the **tools** over MCP in both directions, the **models**, and a **long-term memory** that says where it
came from and can be corrected. It can change the session or the vendor and carry on, and check what was done, what
failed and what it cost.

| | What it is | How it is looked after |
|---|---|---|
| **The foundation** | calls to any model with fallback, MCP and the application's own tools, storage, and the verdicts, budgets and traces around them | kept working and compatible; it grows when an application needs something it lacks |
| **The two things most worth doing** | **1.** managing one agent session reliably from start to end; **2.** long-term memory, and a hand-over to another agent that can be checked | the next work goes here, in the order below |
| **Measurement and upkeep** | the benches, the gates and the records | they serve the two rows above: a measurement says beforehand what its result would change |

Durable jobs, guards and secrets are released and stay supported, on the foundation's terms.

**Media generation is retired** (**D422**). 3.5.3 is the last version that has it, and an application that uses it stays
on that version with every Lyntai package. A new project gives its agent image, video, audio or 3D generation
[through a tool or an MCP server](guide.md#image-video-audio-and-3d-through-a-tool-or-mcp). No package takes its place.

**What stays the application's**: the project an agent works on, which processes may live and who may end them, which
account is used, what an agent is permitted to do, and how several agents work together. Lyntai starts an agent when
the application opens a turn or a run, and ends it when the turn ends or the application closes the run. What is left
after the application itself crashes is the application's to clean up. Lyntai does not become a launcher that stays
resident (design §9, **D219**).

## Where each part stands

_As of 2026-12-24. What is in this repository only cannot be installed from nuget.org yet; `CHANGELOG.md` lists it
under `## Unreleased`. A sample is source to reference or copy, and never a package._

| | In the newest package, v3.5.3 | In this repository only | Samples |
|---|---|---|---|
| **Foundation** | model calls with fallback, budgets and traces; the tool loop; four storage backends | fixes and additions | [Playground](../samples/Lyntai.Playground/Program.cs) |
| **Agent sessions** | one turn at a time on the `claude` and `codex` CLIs: its events, read-only or write, your MCP servers, continuing the conversation | the Agent Client Protocol and HTTP doors; runs kept open across turns; a person answering a permission request; typed failures, retries and account pools; one record of the work that another maker's agent goes on from, with your tools served to it, one turn at a time across processes | Playground, [EmbeddedAssistant](../samples/Lyntai.EmbeddedAssistant/README.md) |
| **MCP, both directions** | an MCP server's tools as the agent's own; the application's tools hosted for a CLI agent, chosen per consumer | an approver before each call; an image a tool returns can reach the model; a text resource and a link are read; a failed hosted call says it failed | [the guide](guide.md#tool-calling-lyntaiagents) |
| **Memory** | named engines; entries that fade and are buried rather than deleted; exact facts that do not fade; the recall walk; forget and prune | corrections with the time a fact held; the same words kept as two happenings; `lookup` and `wander`; write tools behind an approver; read-only views; export and import | [Dreaming](../samples/Lyntai.Dreaming/README.md), [OpenMatters](../samples/Lyntai.OpenMatters/README.md), [Companions](../samples/Lyntai.Companions/README.md) |

## The Agent Client Protocol stays a first-class way in

Any agent that speaks the protocol (ACP) can be opened with `AddAcpAgentSession`, beside the CLI and HTTP doors. The
door starts the agent, reads its events, continues a conversation, cancels a turn and can hand a permission request to
a person. Keeping one process open across turns is an option. How much of this can be relied on depends on the agent,
so each door states every ability as supported, unsupported or unknown ([agent sessions](agent-sessions.md)):

| Agent | What is built | Seen from a real agent | Not in any record here |
|---|---|---|---|
| `claude-agent-acp` | a turn, a run kept across turns, a word sent mid-turn, a steer, background work and the turn its end wakes | recordings on 0.79.0 and 0.84.0 (`docs/FIXES.md`, 2026-12-24). A signed-in consumer on 0.109.1 declined a write, resumed a conversation after a restart and [continued on the same process after a stop](agent-provider-daoris-study.md) | a permission request held for minutes |
| `codex-acp` | a turn | its opening and some recorded turns | everything a kept run needs (AG50) |
| any other ACP agent | a turn, by the protocol's own words; `IAcpExtensionReader` teaches the door an agent's extensions | what its own opening answer states | the rest is unknown until somebody records it; AG50 names one such agent |

The CLIs have doors of their own. `claude` also keeps a run across turns; `codex exec` takes one prompt per process,
so it can only continue a conversation in a new one.

**AG53 and AG50 are different things** (`TASKS.md` Part 518). AG53 is the `claude` CLI door, not ACP: a word sent
while a turn is running, and where it landed. It is built, and waits for one whole `verify`; no live turn has gone
through it. AG50 is ACP, and waits for records this repository does not have: on `codex-acp` a second prompt, a stop
and background work in one process, and on the other agent it names, any completed turn at all.

## The order, and what each step has to show

_`TASKS.md` stays the only list of work. Part 559 records what step 3 must show. No step is tied to a version._

### 1. Finish what is already built

| Open row | What is left |
|---|---|
| AG53 (`TASKS.md` Part 518) | one whole `verify` on the tree that lands |
| the read before and after the lenses, and the options that are off by default (`TASKS.md` Part 538) | the same `verify`; both are measured, and no default moves |
| the instrument for the wandering read (`TASKS.md` Part 541) | the same `verify`, and a person's own reading of the sheet it prints |

**Done when** that `verify` is green and the finished rows are in the archive.

### 2. Two paths an independent application can follow, with evidence

A small application that references only packed Lyntai packages, and is written from the guides alone, follows each path
to its end. **The short form of each is done**: the guide opens with a program for [text, memory or an agent
alone](guide.md#start-with-only-what-you-use) and one that joins two modules, and the package check (`consumer-smoke`) runs them, the
agent's on the scripted stand-in. **Each path now runs whole, from packed packages.** A signed-in session complements the
scripted failures. **The two also run as one** (2026-12-25), the application killed in the middle of a step, and the embedded sample is built
from the packages beside them. **And another maker's agent takes the work over** from one record of it, through one interface (**D429**), one turn at a time in whichever process,
handed over when asked, with the application's own cut-off tool calls looked up first (**D431**). **What people ask meanwhile is kept**, done once, and answered until it was handed back (**D432**), in the embedded sample too, whose loop goes on from the same record (**D433**).
**The embedded sample hands its matter to such an agent and takes it back** (**D434**), with what holds now and never what was taken back; a signed-in `claude` has done it, `codex` on a stand-in alone.
**An application of its own installs it from packages** by the sample's page, and what was done for a message is told before it is done again (**D435**).
**The same packages run on Linux over PostgreSQL** (`consumer-smoke --from … --postgres`, **D436**), on stand-ins for the agents.
A whole `verify` was green on that tree (`TASKS.md` Part 560).

**An application that comes from 3.5.3 or earlier starts a new SQLite database and imports the old one once** (**D430**, [how](guide.md#coming-from-an-earlier-version-a-new-database)).
The package check does it on a database the released 3.5.3 wrote. An application's maintainer has imported a copy of one real database, from an
unreleased build since 3.5.3, with nothing lost. One that 3.5.3 itself wrote is untried, and a whole `verify` remains (`TASKS.md` Part 561).

| Path | What the application does | What its log has to show |
|---|---|---|
| **One agent session** | starts an agent, reads its events, answers a permission request, continues the conversation, stops a turn, meets a failure, closes | every turn has exactly one end; the failure says its kind and whether the prompt had been delivered; a cost the agent did not report reads unknown, never zero; the agent's own process is gone |
| **The two together, across a crash** | asks an agent, corrects what was said from another process, is stopped and then killed in the middle of a step, and goes on | the same conversation goes on and is told what is new, with the words it replaces; the step cut off is told as unknown and is not run again; its cost is unknown |
| **A change of agent** | replaces the agent by another maker's in the middle of the work, and later goes back | the newcomer is told every request as written and by whom, the correction and not what it replaced, what is left to do, each tool's answer with its call, and the step nobody knows the end of; it looks the project's memory up itself and reads the source; once somebody has looked, nobody is asked again; a call of the application's own tool that was cut off is told with its answer and is not made again; a second agent is refused while the first is at work, and gets the work when it asks, with no step in doubt |
| **An embedded assistant handed on** | lets an agent answer in place of its own model, in the middle of a message, across a limit and a crash, and takes the matter back | the agent is told what holds now, with who said it, and nothing that was taken back; it reaches the application's tools behind the application's own question; each message has one reply, whoever gave it; who answers is known after a restart |
| **More requests while it works** | keeps what people ask while an agent is at work, is killed in the middle of one, gets a message again, and hands each answer to whoever asked | each request is asked once and has one answer of its own; a message that comes again adds nothing; the step done before the kill is told and not run again; an answer nobody was told is found after the restart, and no agent is asked for it again |
| **Memory across a restart** | writes with a source, restarts, corrects a fact, reads what holds now, what held then and the history, withdraws something | the current fact is returned and the old one is found as history, each with its source and date; what was withdrawn is gone |

The [session guide](agent-sessions.md) distinguishes the signed-in observations from the failures forced on the
stand-in, including a missing login and unknown cost. Two rows that wait on captures belong to this path:
`TASKS.md` Parts 481 and 485.

Steps 1 and 2 are what a release of the agent and memory work would stand on. When to publish stays the owner's decision
(**D19**).

### 3. One hand-over evaluation that needs no particular host

The [hand-over benchmark](../bench/Lyntai.Benchmarks/Handover/README.md) gives a fresh agent a prepared history.
On 25 December two real readers answered the same questions on six invented histories. See the
[results and costs](../bench/Lyntai.Benchmarks/Handover/README.md#first-two-readers). No ordinary combination earned a
general recommendation. The brief they read has since become the head of the session context, which also carries days, tools' answers and what is left
(**D429**), and **no reader has seen that one**. Three independent dreams improved answers per character for both readers. D398 still needs
evidence per token on a walk the new agent directs, with source checks. [That walk is built](../bench/Lyntai.Benchmarks/Handover/README.md#a-walk-the-newcomer-directs),
on a corpus of its own, and **one reader has taken two arms of it** (25 December, `claude-opus-5-6`, all three reads, over the originals and over one dream of them):

| | Right, and shown by the entries it named | Said so where there is no answer | Memory tokens |
|---|---:|---:|---:|
| the originals | 35 of 36 | 7 of 7 | 80,163 |
| one dream | 36 of 36 | 7 of 7 | 102,810 |

The answers were the same. The one question between them was right both times and lacked half its evidence once. **The dream bought no answer and 28% more
reading**, against **D398**'s 15% gain per memory token, and it cost a run of its own. This is one reader and one dream, so it says nothing about dreaming in
general. **It recommends nothing and moves no default**: fewer reads are not graded beside it, no second maker's reader has walked, and the stories are
invented. Nor did it go through the hand-over of step 2, which has run on stand-ins alone. [What each run can
say](../bench/Lyntai.Benchmarks/Handover/README.md#what-each-run-says-about-handing-work-over) sets them side by side.

**For an application today**: hand over the record with its folder, serve the memory's `lookup` beside it, leave dreaming out, and check the entries an answer names
and not only the answer. The reasons, and what each rests on, are [in the benchmark's
notes](../bench/Lyntai.Benchmarks/Handover/README.md#if-you-are-putting-this-into-an-application).

| What the newcomer must get right | What exists today | What remains to measure |
|---|---|---|
| **Two people with one name** stay two | entries are linked when they carry the same subject name, so somebody has to give the two different ones | how often two real subjects are mixed when the host gives them distinct identities |
| **A changed mind**: the new answer, with the old one still known as old | a caller states what a write replaces (**D215**); with nothing stated, the default recall ranked the newer fact first in 86.4% of 66 questions ([measurements](memory-measurements.md), `lme-update-lyntai-haystack-n70`) | stale answers on real work and the cost of ending a fact early (Part 417, MC8) |
| **The exact words**, and who said them | entries keep their text; the record puts the person's words first and whole, with who said them and where (**D228**, **D429**) | how the newcomer quotes and credits them on real histories |
| **What happened, each time** | the caller can keep the same words as two happenings (**D417**). Rereading the record an entry belongs to put every occurrence in hand, where one lookup did for 3 of 8 questions. One reader that chose its own reads got all 8 right, with and without a dream | the same with fewer reads and with another maker's reader, and use on any real conversation |
| **What dreaming adds** | three early dreams read better than the originals on a public set, with caveats; none since has, beyond noise (**D399**, [the table](memory-measurements.md#dreaming-at-a-glance--every-generator-as-one-performance-test)). The gain per character on fixed packets did not appear for one reader and one dream on a walk of its own, over another corpus: the same answers for 28% more memory tokens | two more dreams, a second maker's reader, and questions the originals alone do not already answer |

**The arms**: nothing handed over, the brief (the record's first words) alone, memory alone, both, and both with a dream. Every arm answers the same
questions, compared in pairs. **The score** counts right, wrong and "I don't know" separately, and beside them the tokens,
calls and time spent on writing, dreaming and reading. The history is public or written for the purpose, never anybody's
private record, and the bar is written down before the first run.

**What the answer changes.** An arm that clears the bar becomes the hand-over the guides recommend, with its cost. Where
none does, the guides give the trade-offs without a default. Dreaming stays an opt-in sample unless it clears the
bar **D398** sets.

### 4. What waits for real use

None of these starts because it would be nice to have. Each names what it waits for:

- **A kept run on another ACP agent** waits for that agent's records (AG50).
- **The memory options that are off by default** (`TASKS.md` Part 538) wait for a gain on another corpus or language. None
  earned it on what was measured ([value review](value-review.md)).
- **Bringing back what is unsettled, or how something felt**, stays a sample until real conversations show that people are
  better served by it (**D415**).
- **A new package, a user profile, fact extraction, and writing to memory shared by several agents** wait as §Sequenced says,
  and the aggregator reading nobody could run here as `TASKS.md` Part 75 says.

## Shipped

| Version | What it added |
|---|---|
| v0.1–v0.31 | **the pre-1.0 line.** The substrate and fallback router; three storage backends; the §9 platform kit (in-process local inference, the agentic tool loop, native tool-calling, MCP, durable jobs with priorities/cron/cancellation, guards); observability, response caching, usage budgeting, rate limiting; semantic + curated memory; recoverable secrets and app-owned storage. **Every 0.x version is unlisted on nuget.org (D44)**, so none is resolvable by a consumer and none carries the SemVer promise, which begins at 1.0. |
| **v1.0.0** (2026-07-28) | **the API freeze** — SemVer 2.0 from here, gated by `ApiSurfaceTests` (D16, amended by D18) |
| v1.1–v1.2.2 | CLI tool-hosting generalized; turn-free backend probe/auth + pinned self-install |
| v2.0.1 (2026-08-04) | the generation platform + a coherent package graph (D24–D25; 2.0.0 is burned — D23) |
| v2.1.0 (2026-08-04) | the generation backends registerable in one line each, and named factories where a constructor could be silently transposed (D28; `docs/task-archive.md` Part 36) |
| v2.2.0 (2026-08-05) | the provider-lifetime seam (D30) and a second agent-session backend (D35) |
| v2.3.0 (2026-08-05) | the pre-release whole-library review — shipped separately only because 2.2.0 was cut from the pushed branch without it (D18, D37; the push-before-release lesson is in pitfalls.md) |
| v2.4.0 (2026-08-05) | app-owned MCP servers on either CLI agent session (D38) |
| **v2.5.0** (2026-08-08) | **long-term memory** — named engines, decay measured in interference, burial rather than deletion (D39–D41) |
| **v3.0.0** (2026-08-17) | **the memory retention model, then the pre-freeze sweep that followed it.** Memory (D45–D66): seven `IMemory*Policy` domains, FSRS as the only shipped curve, RRF the ranking default, a recall that no longer lengthens a half-life, an authoritative fact that takes a slot within the limit, six pre-release migrations folded into one. Everything else (D67–D82): the generation stream door, streaming tool calls, the cross-process job cap, the forget/prune split, the generation router as a trust boundary, every generation backend registered by configure callback, the naming sweep — and `Lyntai.Generation`'s SemVer exemption **withdrawn**, so no package is exempt |
| v3.0.1 (2026-08-21) | **five memory seams two adopting applications had to work around**, all one shape — a registration that resolves and can never run (D83–D86): the composition renderer reachable without an engine, per-entry grades for a curated catalog that mixes provenance, fan-out writes so a blend's second member is not silently empty, a wiring check for a member or policy nothing can reach, and a scope-optional semantic recall. Additive throughout |
| v3.0.2 (2026-08-21) | the adopting applications' next round, same shape as 3.0.1 — a seam that resolves and cannot run |
| v3.1.0 (2026-08-23) | three more adopter reports (D87, D88): a named client that states its own candidates, subject seeding readable at recall, and salience no longer voting on ranking by default |
| **v3.2.0** (2026-09-19) | **the design-closure window** (D159–D165): the wire is a provider and "dialect" leaves the vocabulary, one wallet reaching every attributable kind, the design record's gate exemption narrowed to its seeds, and a BINARY process stream. The generation backends stopped being documented-not-measured — `sd-cli`, ComfyUI (image and video) and a streaming piper TTS backend all measured against real engines — leaving fal's wire the only unmeasured one |
| **v3.3.0** (2026-09-25) | **storage you can read, and ONE owner where there were two** (D166–D189): a file backend in `Lyntai.Storage.Basic`, which replaces `Lyntai.Storage.InMemory` (D171, D173, D174); a chat reads and writes its memory through one seam, and a remember reports what it wrote (D175, D188); live routing moves a whole route, provider and model (D176); a generation pipeline runs as a durable job behind one media-spend gate, with ComfyUI taking inputs and producing 3D (D180, D181, D185); one owner per decorator slot, and one shared source for the SQL adapters' plumbing (D182, D186, D187). Corroboration as verification, offline consolidation and affect were measured and refused (D167–D169) |
| **v3.4.0** (2026-09-25) | **what the consuming apps showed** (D190): a CLI spawn's tools chosen per consumer by configuration, deny-by-default included; an HTTP backend's probe asks its server and lists its models; a graph write reports whether it kept its subjects (D175); a bridge refuses a kind its delegates cannot serve (D147, Breaking); a stopped Automatic1111 WebUI is a down host (D31) |
| **v3.5.0** (2026-09-26) | **what the consuming apps work around** (D191–D194): SentencePiece tokenization for the XLM-R family's ONNX exports (D191, Breaking: the encoding both tokenizers return is renamed `TokenEncoding`); schedules added at run time and job progress as a message code (D192, Breaking: two required `IJobStore` members); text providers registered at run time behind the governed client, and a trace step per front-door call (D193); a stored vector read back by id, filtered nearest-neighbour search, and a graph memory re-embedded in place (D194) |
| **v3.5.1** (2026-09-26) | **removal completeness and the reference window**: a forget racing a graph write no longer leaves the write's vector behind (D90); a sentence-transformers ONNX export is windowed at its own `max_seq_length` (D195); a graph store never reissues an id, now stated and pinned on every backend |
| **v3.5.2** (2026-09-30) | **CLI spawns a host can scope**: a one-shot claude call takes its disallowed tools, settings file, setting sources and strict MCP config per consumer (D190); a null environment value removes an inherited variable, and a runner answers the availability probe itself (D22); completions run in a directory the process owns (D196); an HTTP rerank reports the tokens its server counted (D163) |
| **v3.5.3** (2026-09-30) | **one settings file per hosted call**: a one-shot claude call the tool host serves keeps its consumer's settings file, merged into the host's allow-list, since the CLI applies only the last `--settings` (D190) |

## Open

- **Server/host/launcher + auto-update** stays out of scope for good: a host is an application's concern,
  and the library stays host-free (design §9).

## Sequenced — not open work, each behind a ruling

_One line per step, because a roadmap entry is not a task: nothing below can start until the ruling it names
(`docs/vnext-modular-capabilities.md`, **D218**). A step that becomes startable is filed in `TASKS.md` then._

- **The agent-provider layer** (**D219**) is built: the failure policy, the event stream, the registry, the retry,
  the account, the pool, the brief, an ACP door and the optional usage reading, nine rows closed in
  `docs/task-archive.md` Parts 381 to 392. What a host asked of it since and is still open is `TASKS.md` Part 518.
- **Wave 0 of the vNext RFC** is ruled: RV26 yes (**D220**) and VN1 yes within a bound (**D221**). VN2 chose the
  projection over curated memory (**D224**), and RV27's Track A and RV28 are built on it.
- **Wave 1, a model-free schema-first profile**: the prototype passes RV27's Track A 42 of 42 (test-only code,
  `docs/memory-measurements.md` §5 `profile-prototype-rv28`), and a package follows only through D25's promotion gate,
  which is not passed: `docs/vnext-modular-capabilities.md` §8 says clause by clause what is missing.
- **Wave 2, extraction that picks from a consumer's attribute schema or abstains**, after Wave 1 and only on
  **D217**'s trigger.
- **Wave 3, context sources over the existing composer**. Dreaming remains an opt-in host recipe (**D398**).
  [Dreaming at a glance](memory-measurements.md#dreaming-at-a-glance--every-generator-as-one-performance-test)
  puts every dream generator measured so far in one table.
  An Agent Framework package waits for a second consumer of the mapping (**D216**).
- **Wave 4, shared memory across agents**, when a second host needs a shared scope; orchestration stays the host's.

## Standing maintenance policies

- **The intermittent `verify` failure** is watched, not worked: `TASKS.md` Part 99 says what a recurrence has to show.
- **OTel GenAI semconv watch**: the conventions are experimental and moved to a standalone repo, so pin
  nothing and follow the spec.
- **Dependency refresh**: quarterly `Directory.Packages.props` review; the provider-stub keeps every test and
  e2e run at zero real tokens.
