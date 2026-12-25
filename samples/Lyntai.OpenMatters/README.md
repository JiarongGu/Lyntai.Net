# Lyntai.OpenMatters — what is still unsettled, brought back without a question

A host recipe over a memory engine: a new session opens knowing what a person left unsettled, and a matter that is over stays
over. The memory contract it stands on is [`docs/memory.md`](../../docs/memory.md); the ruling is **D415** in
[`docs/DECISIONS.md`](../../docs/DECISIONS.md).

A second, separate recipe here, [WANDER.md](WANDER.md), looks back on how something felt and how that changed.

[Lyntai.OpenMatters](Lyntai.OpenMatters.csproj) is a referenceable, non-packable sample. Reference the project or copy its sources;
apart from `Program.cs`, the demo, they need Core alone. Run the demo with `dotnet run --project samples/Lyntai.OpenMatters`: two
sessions, no model and no network.

## Three things, kept apart

| What | Where it goes | What it decides |
|---|---|---|
| What happened: "argued with the landlord" | an ordinary entry | nothing here; it stays true after the matter is settled |
| What is not settled: "the landlord still owes the deposit" | `MatterBook.OpenAsync` | that a later session is told, until somebody says it is over |
| How it felt | the entry's `Metadata`, if the host records it | nothing here; read it to choose how to bring the matter up |

A matter is open because someone said so. How strongly it was felt, how often it was recalled and how old it is never open, order or
settle one. So a promise said flatly comes back, and a night that ended in happy tears does not.

## Wire it

```csharp
using Lyntai;
using Lyntai.Memory;
using Lyntai.OpenMatters;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddLyntai(cfg => cfg
    .UseFileSystemStorage(o => o.Root = "memory")      // or SQLite, Postgres, in-memory
    .AddMemoryEngine("companion", e => e.UseGraph())
    .AddOpenMatters("companion"));
using var host = services.BuildServiceProvider();
var engine = host.GetRequiredService<IMemoryEngineFactory>().Get("companion");
var book = host.GetRequiredService<MatterBook>();

// while they talk: the event, and apart from it what it left open
var quarrel = await engine.RememberAsync(new MemoryWrite("me", "chat", "argued with the landlord on the phone"));
await book.OpenAsync(new MemoryWrite("me", "chat", "the landlord still owes the deposit")
    { Links = [new(quarrel.Reference, "left-open-by", Symmetric: true)] });
await book.OpenAsync(new MemoryWrite("me", "chat", "how the interview went"), from: DateTimeOffset.UtcNow.AddDays(4));

// when a session opens: at most three, none raised in the last three days. Both numbers are yours to choose
var matters = await book.ToRaiseAsync("me", "chat", quiet: TimeSpan.FromDays(3), limit: 3);
var firstPrompt = "You are their companion.\n\n" + MatterBook.Render(matters);

// once one was really brought up and is still open
var raised = await book.RaisedAsync("me", matters[0]);

// when they say how it ended: the outcome is stored and the matter ended in one change
if (raised is not null) await book.SettleAsync(raised, new MemoryWrite("me", "chat", "the landlord paid the deposit back"));
```

- **`from` is the day before which there is nothing to ask.** An ordinary recall finds the matter all along.
- **`quiet` and `limit` have no default.** No measurement here says how soon a second mention becomes nagging.
- **Call `RaisedAsync` when a matter was brought up, not when it was put in a prompt.** `ToRaiseAsync` reads and changes nothing.
- **`RaisedAsync` returns null, and `SettleAsync` and `DropAsync` return false,** when the matter was settled, rewritten or raised since you
  read it. Read the book again.
- **`DropAsync` lets a matter go** with a reason and no outcome.
- **Said again while it is open, it is the same matter.** The metadata given now replaces the last, and its day stays unless you give
  another. The same words are a second matter where both name what they came from in `Links` of the same kind and this one names something
  the open matter does not. Words alone reach the one raised last, or else opened last.
- **If your messages have ids, state one:** `new MemoryWrite(…) { Occurrence = "m812" }`. That alone then decides. The same message sent twice
  is one matter, another message is another, and one that repeats a matter already over throws and changes nothing.
- **The words stay exactly as given, and are never the identity.** A matter is an occurrence of its own (`MemoryWrite.Occurrence`), so it
  shares no entry with an event, another matter or an earlier time it was open. Ending one leaves the others, and a `Recheck` another part
  of your host wrote stays its own.
- **A matter that was settled and has come back is opened again,** in the same words and as often as it returns. A copy you kept from
  before acts on nothing. An outcome that repeats an entry you already hold is stored beside it.

## Let a model note one

In the same `AddLyntai` callback, beside `AddOpenMatters`:

```csharp
cfg.AddTool(sp => OpenMatterTool.Create(
    sp.GetRequiredService<MatterBook>(), "companion_left_open", where: () => ("me", "chat")));
```

The host says whose memory it is; the model gives the words and, if the person named one, the day. The tool only opens. To let a
model propose that a matter is over, add `AddMemoryWriteTools`: its `companion_end` waits for your approver. **How well any model
chooses what to note is not measured**, so read what it opens before trusting it.

## What has been shown, and what has not

One authored life in English and in Chinese, three places in the opening, twenty lines of small talk since. Two matters were said
flatly and one with anger. One frightening wait has ended well, and two joyful events are over:

| How the session opens | Still open | Already over |
|---|---|---|
| the engine's recall with no question | 0 | 0 |
| the strongest feelings first | 0 | 3 |
| the strongest feelings not marked resolved | 1 | 2 |
| the matters someone stated | **3** | **0** |

`OpenMattersBaselineTests` holds this table. **It shows what each reading can tell apart when the statement is right, not that people are
better served**: the author of the fixture decided what is open. Three things are not measured: how often a person or a model states a
matter correctly, whether being asked is welcome, and any real conversation. The same tests hold the price: a matter nobody stated is
not brought back.

Can openness be read off the words instead? A small check on real benchmark dialogues did not support it, for feeling or for a word
list ([the record](../../docs/memory-measurements.md), `unprompted-follow-up-signal`).

## Limits

- **`PruneAsync` can remove a matter that has faded.** Prune another scope, or write the matter `MemoryGrade.Authoritative` and give matters
  a scope of their own, because an authoritative entry takes a reserved place in every recall of its scope.
- **Keep matters out of a dream that deletes its originals** ([Lyntai.Dreaming](../Lyntai.Dreaming/README.md), `DeleteOriginals`). A fold
  writes a summary, which is not a matter, so what it folds is no longer brought back.
- **The engine must be a graph engine, or a blend holding one,** over a store that tells occurrences apart, as all four shipped ones do.
  `MatterBook` throws `NotSupportedException` for any other.
- **Each opening of a session, and each `OpenAsync`, reads every live entry of the scope that carries a `Recheck`.** That is cheap for a
  person's matters. It is not meant for thousands of them. What else the scope holds costs little: among 5,000 other entries on SQLite,
  opening a matter took about 10 ms and settling one about 8, where an ordinary write took 4 (one machine, median of seven).
- **One book takes its writes in turn; two do not.** Two processes that open the same words at the same instant can make two matters of
  one. Stating the `Occurrence` prevents that.
- **A matter's sources are read up to the engine's `DefaultLimit` for each kind of link.** Past that a telling may open a second matter.
- **What a person left unsettled is private.** Whoever can read the memory can read it, and so can a provider the prompt goes to.
