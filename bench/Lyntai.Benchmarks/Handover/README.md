# The hand-over evaluation

One agent works through a history and stops. A fresh agent from another maker takes over with only what it is handed, and
answers questions about the work. This folder makes what it is handed, reads its replies and grades them. It is step 3 of
[the roadmap](../../../docs/ROADMAP.md).

It asks in two ways. A **packet** is one message with everything in it. On a **[walk](#a-walk-the-newcomer-directs)** the
newcomer is handed the memory itself, chooses its own reads, and names the entries its answer rests on.

```bash
dotnet run --project bench/Lyntai.Benchmarks -c Release -- --handover check
```

| Command | What it does | Model |
|---|---|---|
| `check` | proves the histories are fair, the grader can tell every mistake it names, and the bar can be missed | none |
| `prepare --set <folder>` | writes 24 packets: six histories, four arms. `--writer stated` also states what each change replaced | none |
| `dream --set <folder> --provider <p> --model <m>` | lets a model dream over each history's memory and adds one more arm. Run it three times for three dreams | yes |
| `answer --set <folder> --reader <name> --vendor <v> --provider <p> --model <m>` | sends each packet in a call of its own and keeps the reply | yes |
| `grade --set <folder>` | grades every reply by rule and applies the bar. `--show` prints the wrong answers beside the right ones | none |
| `smoke` | runs all of it with scripted stand-ins in a folder it then deletes. `walk-smoke` runs the walk's half alone | none |
| `walk-paths` | takes five scripted walks over the walk's questions and prints what each put in hand and its tokens | none |
| `walk-dream --set <folder> --provider <p> --model <m>` | lets a model dream once over the walk's memory and keeps it. Three times for three dreams | yes |
| `walk-read --set <folder> --reader <name> --vendor <v> --provider <p> --model <m>` | asks a reader each question on every arm, or on one with `--arm`. Stopped, it goes on where it was | yes |
| `walk-grade --set <folder>` | grades the kept walks and applies the bar. `--show` prints what was not right | none |

`<p>` is `llama` (any local OpenAI-compatible server), `claude-cli` or `codex-cli`. A reply may also be made by hand anywhere
and saved as `answers/<name>/<packet>.txt`, beside a `reader.json` holding `{"vendor": "...", "model": "..."}`.

## The arms

| Arm | What is handed over | Made by |
|---|---|---|
| `none` | the questions alone | a control: whoever answers from it is guessing, or the questions leak |
| `brief` | the first words another maker's agent is handed: what the host said, what the agent last said each turn and what tools answered, with their days, as far as the bound allows | `SessionContextLog`, `AgentHandover`, `StandardContextRendering`, defaults |
| `memory` | what a short walk through memory gives for each question | the graph engine over SQLite, `WalkAsync` for two steps |
| `both` | the brief, then the memory | the two above |
| `dream-1`, `dream-2`, … | the brief, then the same walk over a dreamt reading of that memory | `samples/Lyntai.Dreaming`, defaults |

Nothing in this folder ranks, condenses or picks an entry. It only writes entries, asks, and lays out what came back.

## The histories

Six invented pieces of work, four in English and two in Chinese, each 36 turns and 180 entries. Every person, firm and
number is made up, and a build of the same source makes the same bytes on every machine. Among everyday entries each history
plants what sixteen questions turn on:

| Kind | Questions in all | What goes wrong |
|---|---|---|
| `namesake` | 18 | two people with one name are mixed |
| `change` | 24 | an old answer is given as the new one, or the new one as the old |
| `quote` | 18 | the words are altered, or credited to somebody else |
| `repeat` | 12 | the same event on several days, or twice in one day, is counted once |
| `joined` | 12 | two entries have to be put together |
| no answer | 12 | something is made up |

## First two readers

**These readers saw an earlier brief**, without days or tool answers (`AgentBriefComposer`, which **D429** took into the session context). The arms with a
brief have other words now, and nobody has read them.

On 25 December 2026 the verbatim corpus `f1a5071580913c20` went to two real readers, each in a fresh call per
packet. Each cell counts **right / wrong / unknown** on 84 answerable questions. On the other 12 both readers
declined to invent an answer in every arm. No answer was unreadable.

| Packet | gpt-6.3-astra | claude-opus-5-6 | Memory characters |
|---|---|---|---:|
| None | 0 / 0 / 84 | 0 / 0 / 84 | 0 |
| Brief | 17 / 7 / 60 | 23 / 4 / 57 | 0 |
| Memory | 41 / 12 / 31 | 42 / 11 / 31 | 28,905 |
| Both | 47 / 13 / 24 | 55 / 5 / 24 | 28,905 |
| Brief and dream 1 | 81 / 1 / 2 | 81 / 1 / 2 | 36,386 |
| Brief and dream 2 | 80 / 3 / 1 | 81 / 3 / 0 | 35,114 |
| Brief and dream 3 | 81 / 2 / 1 | 83 / 1 / 0 | 34,591 |

The brief added 35,657 characters. No ordinary arm cleared the rule for both readers. For example, with both sources
Astra got 47 more right and 13 more wrong than with nothing, below the four-to-one exchange set before the run.
The generator was `claude-opus-5-6`. Each independent dream over the six histories took 12 calls, 467–490 seconds
summed across histories and 57,997–60,930 reported output tokens. The second and third ran in separate directories
in parallel. Only the arm identifiers and file names changed on combining the packets. Packet hashes were checked.
There were 84 successful reader calls. The first dream was scored before running the other two with the same criteria.

Against both sources, mean right answers per 1,000 memory characters improved by 40.4% for Astra and 23.2% for Opus.
Paired 95% intervals for the absolute differences across six histories were +0.35 to +1.04 and +0.14 to +0.79.
Of 11 wrong answers across the dream readings, eight collapsed separate occurrences and three used stale facts.
This warrants a test on independent histories with repeated events, original evidence and a reader choosing its own
lookups. Six similarly structured histories and a fixed two-step walk do not establish the D398 claim per token.

## The grades

Each answer is `right`, `wrong` with the mistake named, `unknown`, or unreadable. They are never added into one score. No model
judges another. Cost stands beside them: characters handed over, tokens, calls and time. A figure nobody reported prints as
`unknown`, never as zero.

`prepare` and `grade` also print **what is in hand**: whether a packet holds everything a question needs, only something
misleading, or neither. That is a fact about the library and no reader's score.

## The bar

It is in `HandoverBar`, and was written before any model read a packet. Start at the cheapest arm, and move to a dearer one
only where every reader shows all of these against the arm held so far:

- at least 10 points more right answers, of the 84 questions that have one
- a paired exact McNemar p under 0.05
- four more right answers for each additional wrong one
- fewer right answers in one history at most

It takes complete answers from two vendors. A reader with more than 5% right on `none`, or more than 5% unreadable on any arm,
carries no verdict, and neither does a stand-in. When `none` is what is left, no hand-over has earned a recommendation. That
does not mean handing over nothing is best: read the pairs `grade` prints.

The dream comparison approximates **D398** in [the decisions](../../../docs/DECISIONS.md) with a fixed walk and characters.
For this diagnostic the threshold is at least 15% more right answers per 1,000
characters of memory, an interval above zero across the six histories, at most two points fewer right answers, and three
separate dreams.

## A walk the newcomer directs

A packet's reads were chosen by this folder, and its cost was counted in characters. On a walk each question starts a fresh
reader behind the library's own tool loop. It decides what to read, in which words, from which entry and when to stop, up to six reads.

| Read | What it gives | Made by |
|---|---|---|
| `lookup` | the five entries closest to some words | a recall through the `lookup` lens |
| `wander` | what was written around an entry, whatever it was about, or around the closest matches to some words | the `wander` lens |
| `retrace` | the record an entry was written in, oldest first, at most twelve entries. For an entry a dream condensed, the originals it came from | the links between neighbours of one record, followed with `MemoryExpansion.IncludedKinds` |

`retrace` is this benchmark's name for a use of what the library has, and no tool the library ships. It needs one thing of a host:
the name of the log or chat each entry was written in, as metadata. No read teaches the memory, so no question changes the next.

**The arms** are `none` (the question alone), `lookup` (that read only), `free` (all three), and `dream-1`, `dream-2`, … (all three
over a dreamt reading of the same memory).

**The entries** are 104, on five matters that run at the same time in one memory: a ferry's pumps, a choir's tour, three beehives, a
mountain road and a cat's medicine, the last two in Chinese. They share no person, entry or plan with the six histories, and no two are
built alike. Things that happen again are worded another way, and a change of mind often does not name what it changes. Each question has
entries near it that look as if they settled it. All but the typed answers are read off the entries, and `check` finds each typed one in an
entry that shows it.

| Kind | Questions | What goes wrong |
|---|---:|---|
| `repeat` | 8 | two happenings on one day become one, or the same trouble elsewhere is counted in |
| `which-time` | 3 | the first or the last time is taken for the one asked about |
| `joined` | 3 | one record says when, another says what |
| `change` | 15 | an old ruling is given as today's, or a refusal, a proposal or the doing is taken for the change |
| `quote`, `who` | 7 | the words of another day, or another speaker |
| no answer | 7 | something is made up |

**The grades** add one to the packet's: a right answer counts only if the entries it names show it. One that names nothing, part of it,
other entries, or everything it saw is `unshown`, and stands apart from `wrong`. `grade` also says whether a walk had been shown
all it needed, so an entry never found and an entry misread are two faults.

**The tokens** are what the reads added to the input of every later call, since each call sends the earlier reads again.

- `llama` and `codex-cli` report the whole input, so the figure is the maker's own: each call's input less the first call's, which held the
  question alone. For `codex-cli` that rests on its maker counting cached input inside the total, which no recording here shows: a walk
  whose figures contradict it prints `unknown`.
- One-shot `claude-cli` reports only part of its input to a caller, so its figure prints as `unknown`. Its output and its cost in dollars
  are reported.
- `--tokenizer <a model's folder>` also counts the same words in that model's vocabulary, for every reader alike. It is a true count and
  nobody's bill. The dream rule uses it only where a maker's own figure is missing, and says so.

**The bar** is the packet's, on right answers their entries show, with 36 questions in five matters. It was written before any model
took a walk, and so was what it decides:

- where `free` clears it over `lookup` for two vendors, the guides tell a host to give a newcomer all three reads
- where it does not, `lookup` alone is what they name
- a dream has to meet **D398** against `free`, per memory token

```bash
dotnet run --project bench/Lyntai.Benchmarks -c Release -- --handover walk-paths --tokenizer <a model's folder>
```

### What the reads put in hand

These are scripts and no reader, on 25 December 2026. They look up the question as it was asked and go on
from what came back, so they say what a reader could have had in front of it and nothing about what it would answer. Corpus `5ee226654eb14810`,
instructions `6b08a524d2bd`, tokens in the vocabulary of `paraphrase-multilingual-MiniLM-L12-v2`. Two runs told the same words (`b65a528fe5f2`).

| Script | All it needs / only part of it or something near / neither, of 36 | Reads | Memory tokens a question |
|---|---:|---:|---:|
| `lookup` | 15 / 20 / 1 | 36 | 134 |
| `wander` | 15 / 19 / 2 | 36 | 221 |
| `lookup`, then `wander` from the first entry | 16 / 19 / 1 | 72 | 364 |
| `lookup`, then `retrace` the first entry | 31 / 5 / 0 | 72 | 448 |
| `lookup`, then `retrace` each record it touched | 36 / 0 / 0 | 116 | 1,180 |

After one lookup, 20 of 36 questions had only part of what they need in hand, or an entry that merely looks like the answer. The three `joined` ones needed two records
reread. The questions were written about records that hold a thread, which favours `retrace`, so this shows what it is for and not how
often a host needs it.

The first draft was worded so evenly that one lookup reached 29 of 33, and no reader could have cleared the bar over it. It was reworded
after these scripts and before any reader. `smoke` now checks that a perfect reader would clear it.

### One reader, with and without one dream

On 25 December 2026 `claude-opus-5-6` took all 43 walks of `free`, and then all 43 of `dream-1`: the same questions, reads and instructions, over
the same memory after one dream by the same model. Corpus and instructions are those named above.

| | `free` | `dream-1` |
|---|---:|---:|
| Right, and the entries it named show it, of 36 | 35 | 36 |
| Right, but the entries it named show only part of it | 1 | 0 |
| Wrong, unknown or unreadable | 0 | 0 |
| Said so where there is no answer, of 7 | 7 | 7 |
| Had been shown all it needed, of 36 | 36 | 36 |
| Reads: `lookup` / `retrace` / `wander` | 203: 110 / 75 / 18 | 178: 89 / 76 / 13 |
| **Memory tokens**, in the vocabulary above | 80,163 | 102,810 |
| the same, a question | 1,864 | 2,391 |
| Calls, output tokens | 246, 40,055 | 221, 36,273 |
| Stated cost, time | $4.853, 1,072 s | $4.371, 942 s |
| Making the dream, once | | 2 calls, 25,719 output tokens, $0.683, 208 s |

**The one question between them is a citation, not an answer.** Asked for a hive's second mite count, the reader said 11 both times, which is right.
On `free` it named the entry that holds the 11 and left out the earlier count that makes it the second, though its first lookup had shown it both. On
`dream-1` it named both, and both are originals. The dream's own entry could not have settled it: it lists the counts "with no hive named",
because the hive stood in the name of the record and not in the words. It took the first place on that page, the earlier count fell off it, and the reader
got that back by retracing the record. So nothing here shows that the dream gave the better citation. One question gained of 36 is p = 1.000.

**The dream made the reading heavier.** 28% more memory tokens, with fewer reads and fewer calls, so each read was longer, and what is read is sent again
with every later call. By **D398**'s rule that is 24.2% fewer right answers per 1,000 memory tokens, averaged over the five matters (paired 95% interval
-0.21 to -0.03), where the rule asks for 15% more. It also asks for three dreams, and one has been read.

**It was not shown to be cheaper either.** The stated cost of the walks is 10% lower, but with the dream itself it is $5.054 against $4.853, and 61,992 output
tokens against 40,055. The dollars also move with the maker's cache: on the question above, the first call of each walk had read no memory
and wrote 31 tokens, and cost $0.0118 on one arm and $0.0047 on the other, which found more of its input in the cache.

**What the two arms show together**: on this corpus, a reader that steers found everything it needed, told new rulings from old (15 of 15) and one
happening from the next (8 of 8), and made nothing up. It did so over the originals alone.

**What they do not show**, and why they recommend nothing and move no default:

- **That dreaming helps or harms in general.** It is one reader, one dream and one run of each arm, so nobody knows how far two runs of one arm differ.
  With 35 of 36 right there was one answer left to gain: this corpus can show that reader a dream that reads lighter, and hardly one that
  answers better.
- **That three reads beat one.** No walk of `none` or `lookup` is graded beside them. The 15 of 36 for `lookup` above is a script's, which looks
  up once in the question's own words. A reader may ask again in others.
- **That it holds for another maker.** The bar takes complete answers from two vendors, so `grade` gives no verdict.
- **That choosing saves anything.** All the entries at once are 2,249 tokens, more than `free` read for a question and less than `dream-1` did.
- **That it holds on real work.** The stories are invented, and an agent of the same maker as this reader wrote them.

## What each run says about handing work over

| Run | Who read | What it can say | What it cannot |
|---|---|---|---|
| [Packets](#first-two-readers) | readers from two makers, every arm | compared in pairs: memory, alone or with the brief, gave more right answers than the brief alone, and more wrong ones | how a reader does that looks things up itself, or with the brief as it is now |
| [Scripts](#what-the-reads-put-in-hand) | nobody | what each read puts in front of a reader | what anybody answers |
| [A walk](#one-reader-with-and-without-one-dream) | one reader, `free` and one dream | that a reader can find, tell apart and cite what it needs here, and that this dream made it read more for the same answers | which reads it needed, whether another dream or another maker's reader would do the same |
| [The guide's program](../../../docs/agent-sessions.md#go-on-where-another-agent-or-process-left-off) | scripted stand-ins, from the packages | what crosses to another maker's agent: requests, corrections, what is left, what tools answered, the step nobody knows the end of, and sources | how well a real agent goes on from it |

**The walk did not go through the hand-over the library ships** (`SessionContextLog`, **D429**), so 35 and 36 of 36 are not that one's figures. It used this
folder's three reads over this folder's memory. The shipped one hands over the record, with the rest in files, and a host can serve the memory's
`lookup` beside it, with `wander` as a lens of the same tools. It ships no `retrace` tool, which nearly every walk here used. Whether the files, or
an entry opened with its neighbours, do as well is not measured.

## If you are putting this into an application

What the runs above support today. Each line says what it rests on, and none is a measured best.

- **Hand over the record, and let the newcomer look the rest up.** `SessionContextLog.Open` with a `folder`, and your memory's `lookup` served beside it
  ([the program](../../../docs/agent-sessions.md#go-on-where-another-agent-or-process-left-off)). What crosses is checked from the packages, on stand-ins.
  How well a real agent goes on from it is not measured, so try it on work of your own first.
- **Do not dream for the sake of a hand-over.** Here it bought no answer and 28% more reading, and it has a cost of its own. If you dream for another
  reason, keep the originals searchable and have answers rest on them.
- **Put what tells two entries apart into the entry's words**: which hive, which customer, which day. A dream reads the words, and one that is not told which hive
  cannot say. Keep who said it and where it was written as metadata too, and name those keys in `showMetadata`, or the newcomer never sees them.
- **Check the entries an answer names, and not only the answer.** The one miss here was a right number with half its evidence. For *which time*, *how often* and
  *what changed*, ask for every happening the answer counts, the earlier ones included.
- **Bound what a read returns, and how many there are.** Each read is sent again with every later call, so an early long one is paid for the most. Six
  reads were enough here.
- **Ask first whether the memory needs reading by choice at all.** This one is 2,249 tokens whole, about what choosing cost. No reader has been given it whole, so
  whether its answers would be as good is open.
- **Compare tokens, not dollars, between two set-ups**, counted by one tokenizer for both. A stated cost moves with the cache, and a figure nobody
  stated is unknown and not zero.

## What it cannot show

- **The histories are written, not lived.** They repeat one plan six times, so 84 questions are fewer than 84 independent ones.
- **The brief is cut to 6,000 characters**, and on these histories every tool answer goes first. It holds all the evidence for 24 of the 84 questions,
  by `prepare` on 25 December 2026. `grade` also prints the score without the 18 questions that ask when.
- **A packet's reader cannot look anything up.** Its walk is fixed, one per question, and it knows the question. The walk above is for
  a reader that steers, and one reader has taken two arms of it.
- **The walk's memory is small.** All its entries at once are 2,249 tokens in the vocabulary above, so it cannot show that reading by choice
  beats handing over everything.
- **Memory runs without an embedder**, on words and links alone.
- **Characters stand in for tokens** in a packet's dream rule, because makers count tokens differently.
- **`--writer stated` is a ceiling.** Somebody told the memory what replaced what. Report it apart.
- **The answers are in this folder's source.** Run a newcomer where it cannot read the repository. `answer` runs a CLI from an
  empty folder and gives `claude` no tools, but `codex` keeps a read-only sandbox that can still read the disk.
