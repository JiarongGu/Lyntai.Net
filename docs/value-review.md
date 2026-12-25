# Value review — what each part is for, and what stays (2026-12-24)

What every package gives that nothing else here does, what was measured about it, what this review removed or kept,
and what would change the answer. Read it before proposing to remove a part, or to bring one back.

**It is a record of that day's working tree**, `1e5a8ad8b` plus uncommitted work. The rules are the decisions it
cites, the figures belong to the records it links or to the run named beside them, and a later decision wins over a line here.

## The standard

The owner's: a part goes when **testing shows it does not work and it has no purpose of its own**. Both halves.

- One metric is not the first half. A benchmark measures one use, and an option can be meant for another.
- "Nobody was found using it" and "nobody has built the other half yet" are not evidence that it does not work.
- A second way to do the same job is a candidate, when what is left does the whole job.
- A released type is frozen (**D70**). Removing one is a disclosed break naming what a caller does instead
  (**D18**, **D161**), and a storage break waits for a major.

## The eleven packages

All eleven stay. Each one's boundary isolates a dependency a consumer may refuse (**D25**); none passed by its size.

| Package | Only it gives | Measured | What would end it |
|---|---|---|---|
| `Lyntai` | the one-line start: Core, the dependency-free backends, both halves of MCP; no code | 3.2 MB published, 0.21 MB trimmed (`docs/AOT.md`, an older package set) | its closure needs a native or platform dependency (**D26**) |
| `Lyntai.Core` | every contract and engine: routing, governance, memory, jobs, traces, tools | LoCoMo below; the baseline in `CLAUDE.md` | nothing: every package needs it. A part of it leaves through **D25** or the gate in **D221** |
| `Lyntai.Providers.Basic` | the HTTP, `claude`, `codex` and agent-protocol backends, and static embeddings | 917 recorded agent turns replayed through the protocol reader, no argument lost (`docs/FIXES.md`, 2026-12-24); static embeddings level with a transformer on the default recall, 10 points behind with semantic seeds (`docs/memory-measurements.md` §5, `locomo-retrieval-static-embedder`) | a backend in it needs a dependency: that backend leaves, not the package |
| `Lyntai.Providers.LlamaSharp` | a GGUF model in the process, with no server or port | loads and answers behind a live gate; **no speed or quality figure against `llama-server`** | LLamaSharp stops tracking llama.cpp, or no host needs a model without a server |
| `Lyntai.Providers.Onnx` | a transformer embedder or reranker in the process | reproduces a reranker's published scores to four decimals (`rerank-screen-onnx-runtime`); embedded every LoCoMo figure below | static embeddings match it with semantic seeds |
| `Lyntai.Storage.Basic` | memory and readable files, with no driver | a file recall's write-back 7.15–7.39 ms p50 (`storage-writes-recall-writeback`) | nothing measured points there; the tests and the bundle stand on it |
| `Lyntai.Storage.Sqlite` | every domain in one file beside the app's own tables | graph recall p50 10.4, 18.5 and 42.0 ms at 1k, 10k and 100k entries (`scale-graph-sqlite-sequential`) | nothing measured points there |
| `Lyntai.Storage.Postgres` | the domains shared by several processes, with pgvector | a linked write 54 → 18 ms, a write-back 137 → 33 ms after one fix (`docs/memory-measurements.md` §5) | no host shares a store across processes |
| `Lyntai.Tools.Mcp` | MCP in both directions, and the protocol's SDK with it | both directions pass their tests, a real server behind a live gate; no figure | the SDK arrives with Core anyway, so the boundary isolates nothing (**D142**) |
| `Lyntai.Secrets.Dpapi` | a vault key sealed to a Windows machine or user | round trips and refusals, tested on Windows; no figure needed | Core can reach DPAPI with no package |

`Lyntai.Generation` left on 2026-12-24 (**D422**), so the table above has ten rows where the review read eleven.

**Where the surface grew.** Before that cut, since 3.5.3, `Lyntai.Core` went from 456 public types to 733. 142 of the new ones are in
`Lyntai.Agents` and 117 in the memory namespaces. None of those is released, so each can still change without a break. Eleven left
later that day (**D421**).

## The memory options that are off by default

`memory-locomo --retrieval` over the whole sample, 1,536 paired questions, `all-MiniLM-L6-v2` in process, an answer
counted when its evidence is on the page:

| Run | Default recall | With semantic seeds | Plain vector search (the control) |
|---|---|---|---|
| no option | 988 | 1,080 | 990 |
| hub correction, 10 | 988 | 1,084 (+13 −9, p = 0.52) | 990 |
| hub limit, max incoming 5 | 975 (+7 −20, p = 0.019) | 1,051 (+5 −34, p < 0.001) | 990 |
| hub limit, mutual nearest 5 | 943 (+16 −61, p < 0.001) | 1,022 (+7 −65, p < 0.001) | 990 |

- **Both hub limits left the library later that day, and stay in the bench** (**D421**). They do not improve an ordinary recall: over this
  sample each lost answers past noise, with semantic seeds and without. That is one use, and they were built for another, a walk that reaches
  fewer hubs. There each did its job on both slices measured, though ten LoCoMo conversations then showed each walk finding less that was new: arrivals on hubs fell by 1.1 and 3.9 points with mutual nearest, and by
  2.9 and 6.2 with max incoming (`docs/memory-measurements.md` §5, `divergent-options-docs-n176`).
- **Choosing edge kinds does not do the same job.** `wander`, or a kind weighed 0, follows no similarity edge at all. A limit refuses some of
  them as they are written and keeps the rest, for a lens that should still follow a resemblance. `wander` lands on hubs less often
  still, and a walk over every kind finds more new records per entry, so neither replaces the other.
- **What a limit costs.** It acts on the write, so every read of that store gets it, an ordinary recall included. On the second slice the
  walk also brought back less that was new, by 0.030 and 0.043 records per entry. Compare both reads on your own records.
- **What would change that.** *Bringing one back*: a gain past noise with another corpus or embedder, on a walk of at least 100 questions a slice
  or on an ordinary recall. Until then a host that wants one copies the class, which needs nothing the library does not publish.
- **Hub correction stays, off.** No gain here past noise and no harm, and the use it was asked for, Chinese text with another
  embedder, has not been measured. No gain there either would make it a candidate for removal.
- **What was compared.** Before the lens work (`d866fb678`) and after it, all 4,608 LoCoMo rows have the same page and hit, and all
  1,440 paired `memory-sweep` rows (30 seeds, the live forgetting arms) the same hit and score. A second LoCoMo run, over a build
  that holds this review's ranking, storage and first removal below, has the same 4,608 pages again. **Neither accepts the tree as it
  now stands**: other code changed after that build, and the tree needs `verify`.

## Removed or replaced by this review

| Gone | Why | What does the job now | What would bring it back |
|---|---|---|---|
| `GraphNeighbour.KindDegree` and `MemoryTraversalEdge.ToKindDegree`, never released <!-- link-ok: the removed names are the row's subject --> | every neighbour read paid for a count nothing read: 14% to 32% more in a small emulation. Whoever asked for it no longer wants it | a read's choice of edge kinds (**D388**) | a policy measured to gain from it (**D397**) |
| The half of the `storage-scan` command that read the files on every recall | its question is answered (1.9 s at 10,000 records, against a bar of 100 ms), and that design never shipped | `storage-writes` keeps the half that times the shipped write-back | the file store asked to read its files on every recall. **D171** names the commit that reads the bench back |
| Four internal readers of the `claude` and `codex` usage fields, and two of the embed and rerank ones | several readers of one fact, which did not agree on what a silent wire means | one reader a wire, null where it said nothing | nothing: the old forms gave no fact the new ones do not |
| Two copies of how a provider pool keeps its keys, several of the rule that adds two usages, and the failure rules the protocol door borrowed from the `claude` folder | the same code more than once, and shared code in one vendor's folder | one internal type for each | nothing |
| Ranking a signal whose weight is 0 | the sort was multiplied by zero | the signal is skipped, with the same order and scores (**D62**) | nothing |
| The `memory-consolidation` sweep | it asked whether a pass over stored memory finds links the write missed. No rule reached twice the base rate and a quarter of the missing links in either language (cosine AUC 0.773 in English, 0.519 in Chinese). A similarity pass only repeats what a write does with a lower floor, so another embedder does not reopen it | a write's own similarity links, and their floor. A model that reads a window of memories is another idea, with its own recipe and bench (**D398**, `memory-corpus --dream`) | that model pass meeting **D398**'s rule, never another similarity or structural rule. **D168** names the commit that reads the bench back |
| The `memory-affect` sweep | it asked whether a message's emotional arousal predicts being asked about later. On LoCoMo it does not: 0.474 against messages of the same length, where 0.60 was the bar, and the raw 0.544 is length | nothing here for feeling: a host can still act on it through its own salience, retention and seed policies. What is left unsettled has a recipe that does not read feeling, `samples/Lyntai.OpenMatters` (**D415**) | real use whose later questions are seen to follow feeling, from a host's own access log or a benchmark that asks about feelings; not LoCoMo with another rater. **D169** names the commit that reads the bench back |

| A walk's kind shares, and the two hub limits, never released | each lost answers over LoCoMo: 21 lost and none gained for the shares, a net 13 to 58 lost for the limits | the edge kinds a lens follows; the classes in the bench, over public seams | a gain past noise on another corpus (**D421**) |
| Ten public types of the account pool's rules, never released | opened for one host to store the pool's state itself (**D247**), and that host no longer does | `AgentAccountPool`, on the same rules | a host that must keep the pool's state in its own store |
| `MemoryEviction`'s three older overloads, **released** | each only forwarded, with no way to name the row just written | one method each, with an optional argument; the source of a caller does not change, its build does | nothing |

**One released member left, `MemoryEviction`'s, and no feature a consumer could have been using.** The other changes that landed with this review are
fixes: `CHANGELOG.md` under `## Unreleased`, and `docs/FIXES.md`, 2026-12-24.

## Kept, though it looked like a candidate

| Part | Why it looked like one | Why it stays | What would change that |
|---|---|---|---|
| The session context's Seed form (**D344**) | no vendor's writer ships. The hand-over brief the context overlapped was taken into it since (**D429**) | the owner made Seed the main path, and a missing writer is work not done | a written conversation that the real agent will not resume, or that costs more than the brief |
| `TransientProviderPool<TProvider>` and `UseTransientProviders()` (**D30**) | `UseProviderPool` with an `IdleTimeout` of zero looks the same | released, and not the same: at zero the pool still holds the last instance until the next call and builds one at a time, where this one holds nothing | a measurement or a report against it, in a release that takes breaks |
| `DiagnosticityWeight`, at 0 (**D62**) | measured and refused | refused for a graph of co-recall edges. Tried on graphs of subject edges only, weight 1 cut the `topical` miss by more than half on 8 of 8 seeds (`fan-subject-graphs-n8`); costs a recall nothing at 0 | a real annotated store where it does not help, in a release that takes breaks |
| `SalienceWeight` in ranking, at 0 (**D89**) | off by default | the same signal slows forgetting and guards admission, and one line turns the ranking half on | the signal going from those two as well |
| Three ranking policies | three answers to one question | fusion is the default, the multiplicative one has a floor with a meaning, the composite mixes both; their shared rules are one implementation | two of them returning one order on every shape of the sweep |
| `VectorToolSelector` (**D120**) | an extra model call before a tool turn | picks the right one of 35 tools 81.5% of the time, where chance is 3% (`affordance-roster-catalogue`) | a model that chooses as well from the whole roster at the same cost |
| `JudgeAgreement`, `IPairwiseComparer` | no caller was found | released, and they check a judge rather than score a reply | evidence against them; the absence of a caller is not |
| The `memory-fan` sweep | it measured an idea that failed | it measures `DiagnosticityWeight`, which still ships, and found where it works | that option going |
| The `memory-density` sweep | it was written to refute a tier that was then refused for other reasons (**D106**) | it did not fail: a correction and a recurrence came apart (AUC 1.000). What it measures, `SalienceContext.SimilarCount`, is released, and a host's salience policy can read it. This is the only bench that checks the count with a real embedder. The figure itself is weak: one authored pair in five translations, with the count capped at the six neighbours a write asks for. `--languages` is what gives a verdict at all, since one language is one pair | the count going, or a corpus with real corrections and recurrences that answers it better |

## What this review did not establish

- No full `verify` and no paid or signed-in backend. Each part was checked by its own tests and the prose gates. The storage and
  memory changes ran theirs on Postgres too.
- No count of outside users. Every "no caller" above means none in this repository and none that was looked at beside it.
- Nothing about a language other than English, or a second embedder, in the option table.

## Checking it again

```bash
# the table of options: run each part (1/3, 2/3, 3/3), without and with --with, then pair the two sets
node devtools/dev.mjs memory-locomo --retrieval --no-judge --no-rerank --arms "lyntai,+sem,vector" --shard 1/3 --with mutual-nearest=5
node devtools/dev.mjs bench-compare <before.jsonl> <after.jsonl>
# the options on a walk: two slices that share no entry, over records of your own
node devtools/dev.mjs memory-divergent --dir <records> --chunks 500
node devtools/dev.mjs memory-divergent --dir <records> --chunks 500 --skip 500
# what 3.5.3 released, against what the tree holds
git diff v3.5.3 -- tests/Lyntai.Tests/Api/Baselines
# a retired sweep, run from a checkout of the commit that still has its command
git worktree add <dir> 1e5a8ad8b
```

`LYNTAI_ONNX_EMBED_MODEL_DIR` names the embedder, and `docs/GATES.md` §`memory-*` says how runs pair. Raw rows stay
untracked in `devtools/_bench-results/`.
