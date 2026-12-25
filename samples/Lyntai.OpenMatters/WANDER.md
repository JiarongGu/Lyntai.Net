# Feelings in a wander — how something felt, how that changed, and what it brings back

A second, separate recipe in [this sample](README.md). Someone dreads forgetting their lines, the rehearsal goes well, they start to look
forward to it, the night passes, the costume goes back. Months later any one of those leads to the others, in order, each in its own words
with its day and where it was said. A flat remark about something long over counts as much as a frightened one, and nothing needs to be
unsettled.

It is the engine's own `wander` with one lens of its own. There is no second store, no second search and no word list. The memory contract
is [`docs/memory.md`](../../docs/memory.md). Feeling chooses nothing here, as **D169** in [`docs/DECISIONS.md`](../../docs/DECISIONS.md) rules.

## From a `wander` you already have

Two additions where the engine is built, and `KeepAsync` where such a thing is said. Everything else you call stays as it is.

```csharp
using Lyntai;
using Lyntai.Memory;
using Lyntai.OpenMatters;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddLyntai(cfg => cfg
    .UseFileSystemStorage(o => o.Root = "memory")
    .AddMemoryEngine("companion", e => e.UseGraph(lenses: FeelingWander.Lenses))   // 1. the lens, beside lookup and wander
    .AddFeelingWander("companion"));                                               // 2. links what belongs together
using var host = services.BuildServiceProvider();
var engine = host.GetRequiredService<IMemoryEngineFactory>().Get("companion");
var feelings = host.GetRequiredService<FeelingWander>();

// while they talk: the exact words, what they belong to, when, and where they can be read again
var dread = await feelings.KeepAsync(new MemoryWrite("me", "chat", "下周末演出，我怕到时候忘词"),
    thread: "话剧", at: new DateTimeOffset(2026, 3, 2, 22, 0, 0, TimeSpan.FromHours(8)), source: "chat/8841", felt: "声音有点抖");
await engine.RememberAsync(new MemoryWrite("me", "chat", "下雨没带伞"));   // anything else is an ordinary entry, as before
await feelings.KeepAsync(new MemoryWrite("me", "chat", "有点期待周末了"),
    thread: "话剧", at: new DateTimeOffset(2026, 3, 8, 23, 0, 0, TimeSpan.FromHours(8)), source: "chat/8917");

// when the subject comes up again
var moments = await feelings.AboutAsync(new MemoryQuery("me", "chat", "演出", Limit: 3), maxItems: 12);
var forThePrompt = FeelingWander.Render(moments);

// when nobody named it: an open wander, as it always was, comes upon one moment, and that moment's reference opens the rest
WanderMoment? met = null;
await foreach (var step in engine.WalkAsync(new MemoryQuery("me", "chat", "没带伞") { Lens = MemoryLenses.Wander }))
    met ??= step.NewItems.Select(feelings.Read).FirstOrDefault(m => m.Thread is not null);
var whole = met is null ? [] : await feelings.FromAsync(met.Item.Reference, "me", maxItems: 12);

// to check what was really said, an ordinary lookup finds the same entry
var found = await engine.RecallAsync(new MemoryQuery("me", "chat", "忘词", Detail: MemoryDetail.Full) { Lens = MemoryLenses.Lookup });
var said = feelings.Read(found.Items[0]);   // said.Words, said.At, said.Source
```

- **`thread` is the host's name for one thing going on.** Whoever calls `KeepAsync` decides it; nothing guesses that two remarks belong together.
- **What one moment brought back of another is a declared link:** `Links = [new(earlier.Reference, "reminds-of")]` on the write. The walk
  follows it into the other thread, which comes back after the topic's own.
- **`felt` is what the host noticed and the words do not show.** It is printed beside them, and it is never searched, ranked or quoted.
- **The entry's text is the exact words and nothing else,** so an ordinary lookup reads back what was said. `thread`, `at`, `source` and
  `felt` are notes in its `Metadata`.
- **The same words are one moment for each instant, source and thread.** "I'm so happy" at 14:00:00 about the painting and at 14:00:22 about
  the trip are two. The same call again is the first one, with the notes given now, so a retry adds nothing.
- **If your messages have ids of their own, you can state the moment yourself:** `new MemoryWrite(…) { Occurrence = "m5/1" }`. Your key then
  decides alone, so writing it again puts a wrong time, source or thread right. One message about two things needs two keys. After a
  changed thread, `RelinkAsync` drops the link to the old one.
- **The container has one thread key.** If you already call `AddMemoryThreadLinking`, pass its key: `AddFeelingWander("companion", "conversation")`.
- **To follow relations of your own,** register your lens under the recipe's name, `[FeelingWander.Lens] = FeelingWander.Lenses[FeelingWander.Lens] with
  { Traversal = new KindWeightedTraversal(new Dictionary<string, double> { ["same-matter"] = 1 }, otherKinds: 0) }`. `AboutAsync` and `FromAsync`
  then follow those kinds alone, and thread links only where you name them. State a relation with `Symmetric: true` to walk it from both ends.
- **If your engine's threads are whole sessions, group by another key:** `new FeelingWander(engine, "story")`, registered by you.
  `AddFeelingWander` sets the key the engine threads by as well, and the container has one.
- **To let a model look back by itself,** register the recipe's tool, which answers with `Render`'s dated lines:
  `cfg.AddTool(sp => FeelingWanderTool.Create(sp.GetRequiredService<FeelingWander>(), "companion_look_back", () => ("me", "chat"), maxItems: 12))`.
- **To walk step by step and stop when you like,** call `engine.WalkAsync` with `Lens = FeelingWander.Lens`, set `MaxItems`, and read each item
  with `feelings.Read`.

Run the example with `dotnet run --project samples/Lyntai.OpenMatters -- wander`: two sessions, no model and no network.

## Which read for what

| You have | Call | It brings |
|---|---|---|
| a word, and want what was really said | an ordinary `lookup` | the entries that match |
| a word, and want whatever it brings to mind | `wander` | the matches, what was written next to them, what is linked to them |
| a topic | `AboutAsync` | its moments, a whole thread at a time and in order |
| one entry, from any of the above | `FromAsync` | what that entry belongs to, whole and in order |

- **The host decides which to call, and when.** `wander` is not narrowed for this: it wanders, and the host opens what it came upon if that
  seems worth telling.
- **An experience is another way through the same entries,** by the thread and the links stated between them. Nothing is stored a second
  time, and opening one searches for nothing.
- **Search again by the moment's words and you may get another.** "I'm so happy" was said about the painting too. A reference is that one.
- **What was written next to an entry led the wander to it, and is no part of it.** `FromAsync` leaves it out. An entry in no thread and
  linked to nothing comes back alone.
- **Its own thread comes first and takes its places first.** That is the entries with its value under the thread key that the lens's links lead
  to. What is linked to it has what is left of `maxItems`; `Thread` tells the two apart.

## Why not `wander` as it is

A walk for "演出" over the six moments of the play, told between other things ([the tests](../../tests/Lyntai.Tests/Memory/FeelingWanderTests.cs) hold this table):

| Walk | Of the play | Unrelated |
|---|---|---|
| `wander`, defaults | 2 | 0 |
| `wander`, `MaxItems = 12` | 6 | 6 |
| `AboutAsync`, `maxItems: 12` | **6** | **0** |

- **The default bound is twice the matches,** so one match brings one companion.
- **`wander` also follows what was merely written next to it,** which is what you want for "what else was going on then". Use it for that.
- **Leave a kind out in the lens, not in what a walk returns.** Two moments written back to back are linked twice, and a walk reports the
  neighbour under one of the two kinds, so dropping `precedes` and `follows` afterwards breaks the thread (3 of the 6). The lens never
  asks for those kinds, so the thread's own link is the one that is read.

## So that an old feeling is not taken for today's

- **`Render` and the recipe's tool date every line.** The engine's own memory tools and a composed prompt print no metadata, so through them a
  moment is its words with no day. Do not give a model moments that way.
- **`ValidFrom` is not used.** A prompt would print "怕忘词 (valid from 2026-03-02)", which says the dread began then and still holds.
- **A later moment never ends an earlier one.** `KeepAsync` refuses a write that states valid time or supersedes: both were true on their day,
  and an ended entry leaves an ordinary recall.
- **The same words said later are another moment.** In one entry the second would take the first one's thread and date.
- **Looking back changes nothing.** No strength, link or order moves, so what is looked at often does not come to lead.

## What is the library's, and what is only this sample

| The library | This sample (copy or reference it) |
|---|---|
| the store, the search, `WalkAsync`, lenses, thread links, declared links, metadata, entries told apart by `MemoryWrite.Occurrence` | the lens's settings, what makes the key of a moment, the names of its notes, the order and wording of the block, the tool |

## Limits

- **No model, no real conversation and no person has tried it.** The tests show that what was filed under one thread comes back whole and in
  order. They do not show that anyone is better served, or that a host files things correctly.
- **The topic has to match something.** By words, at least one moment must hold one of them: a thread named "演出" whose moments never say so is
  not found by it. With a vector channel (`AddMemorySemanticSeeds`) meaning is enough, and then something is always nearest, so judge how near.
- **A thread longer than `maxItems` is cut to what lies nearest the match,** which can leave out how it ended. Raise it, or ask about the end.
- **A wander may come upon nothing.** By default it holds twice its matches, so one match brings one companion. Raise `MaxItems` to look further.
- **In a blend, name `UseGraph` before any other member.** An ordinary remark goes to the first that can take it, and outside the graph it has
  nothing next to it, so no wander leads on from it and `FromAsync` returns nothing for it.
- **Entries already stored stay as they are.** Those that carry the thread key are walked with the new ones, and `RelinkAsync` links any written
  before threads were linked. They do not say when they were said, so they open their thread in the order written. Those without the key
  join no thread and are found as before. A moment kept in the same words stands beside the old entry.
- **The store has to tell occurrences apart.** The four the library ships do. Over one of your own that does not, `KeepAsync` throws
  `NotSupportedException` and writes nothing.
- **Threads are linked in the order written** and shown in the order they happened. They run across the scopes of one task.
- **`PruneAsync` can remove a moment that has faded,** and the thread breaks where it stood. A moment is private: whoever can read the memory reads it, and
  so does a provider the prompt goes to.
- **Run on the in-memory, file and SQLite stores.** Not on Postgres.
