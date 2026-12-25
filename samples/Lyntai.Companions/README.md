# Lyntai.Companions — the same words, each companion's own understanding

Several companions live in one application. Somebody says "let's stop here", and each makes something different of it. One of them remembers a
remark another made, and thinks the two lines over together. Later one of the lines is corrected. The application wants to know whose
understanding is worth another look. Each companion wants to say which lines moved it and why it weighed them so, and to decide alone. In a
new session it wants to be led back by the topic to the words, as they were then and as they are now.

```
dotnet run --project samples/Lyntai.Companions                    # three days over one SQLite file, opened anew each day
dotnet run --project samples/Lyntai.Companions -- home.db 1       # or a day at a time, each in a process of its own: then 2, then 3
```

No model and no network, and everyone in it is made up. The rulings are **D425** and **D427** in [`docs/DECISIONS.md`](../../docs/DECISIONS.md);
the memory contract they stand on is [`docs/memory.md`](../../docs/memory.md).

## Three kinds of memory, kept apart

| What | Its task | Who writes it | What a correction does to it |
|---|---|---|---|
| What was said, word for word, by a person or aloud by a companion | `said` | the application | the first words end, and stay readable with the reason |
| What a companion made of it, and what it lived through | one for each companion | that companion | nothing. It is marked as worth another look |
| What a project found out | one for each project | whoever works on it | nothing |

**A companion is not a project.** A companion takes its understanding from one project to the next; a project keeps its experience when the
companions change. So each has a task of its own, and no recall, change or forgetting crosses from one to another.

## Put it in your project

[Recipe](Recipe) is a class library that needs `Lyntai.Core` alone. Reference it from a checkout of this repository, beside a store:

```xml
<ProjectReference Include="..\Lyntai\samples\Lyntai.Companions\Recipe\Lyntai.Companions.Recipe.csproj" />
<ProjectReference Include="..\Lyntai\src\Lyntai.Storage.Sqlite\Lyntai.Storage.Sqlite.csproj" />   <!-- or Storage.Basic, Storage.Postgres -->
<PackageReference Include="Microsoft.Extensions.DependencyInjection" Version="10.0.0" />           <!-- unless your host brings it -->
```

```csharp
using Lyntai;
using Lyntai.Companions;
using Lyntai.Memory;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddLyntai(cfg => cfg
    .UseSqliteStorage("home.db")
    .AddMemoryEngine("home", e => e.UseGraph())
    .AddSharedWords("home"));
await using var home = services.BuildServiceProvider();   // disposing it closes the file
var words = home.GetRequiredService<SharedWords>();
var ahe = words.CompanionOf("companion/ahe");
var shitou = words.CompanionOf("companion/shitou");

// what was said, a companion's remark included, under the ids your application already has
var said = await words.KeepAsync("Let's stop here", by: "xiaoman", source: "table-7/12");
var remark = await words.KeepAsync("Xiaoman gets short when tired, not cross", by: "shitou", source: "table-7/14");

// each makes of it what its own life suggests
var door = await ahe.RememberAsync("last time Xiaoman said that and shut the door", source: "table-3/8");
var alone = await ahe.UnderstandAsync("Xiaoman wants to be alone", [new(said, "I heard a goodbye")],
    source: "table-7/13", why: "that is how it went last time", because: [door]);
await shitou.UnderstandAsync("Xiaoman is worn out", [new(said, "the voice was low")], source: "table-7/16");

// one remembers the remark, and thinks the two lines over together
await ahe.ChangeAsync(alone, "Xiaoman is tired, and not sending me away", why: "Shitou has seen this more often than I have",
    source: "table-7/15", of: [new(said, "the evening does end here"), new(remark, "short is not cross")]);

// later one line is corrected
await words.CorrectAsync(said, "Let's stop the chapter here, and do stay", why: "too few words", by: "xiaoman", source: "table-9/2");

// a new session: the topic leads back to what each thinks now, and to every line behind it, then and now
foreach (var held in await ahe.RecallAsync("stop here"))
    foreach (var line in held.Influences)
        Console.WriteLine($"{held.Text}, because {held.Why}: {line.Heard?.By} said \"{line.Heard?.Text}\", now \"{line.Now?.Text}\"; {line.Effect}");

// whose understanding is worth another look; each decides alone
var tired = (await ahe.ToReconsiderAsync())[0];
await ahe.ChangeAsync(tired, "Xiaoman wants company and no more writing", why: "stay was the word left out", source: "table-9/3");
var worn = (await shitou.ToReconsiderAsync())[0];
await shitou.KeepAsync(worn, why: "the tiredness was real, and the correction does not touch it", source: "table-9/3");
```

- **An understanding names every line that shaped it**, each with what the companion took from it (`Influence.Effect`), and `Why` holds how it
  weighed them. A correction of any one line brings it up, and `Influence.Changed` says which line that was.
- **`RecallAsync` finds by what the companion thinks or once thought, by what it lived through, and by the words themselves**, the first ones
  included. It returns what the companion thinks now.
- **`ToReconsiderAsync` changes nothing and decides nothing.** Show it to a person, or put it before the companion's model. It returns what
  rests on words that were corrected, withdrawn (`WithdrawAsync`) or erased since the companion last thought it over.
- **`ChangeAsync` needs no correction**: a remark remembered later is reason enough. The old understanding stays in `Before`, with its own lines
  and reasons. With no `of` it rests on the same lines, as they read now.
- **`KeepAsync` records why**, and what the words said when the companion decided (`Kept`). It comes up again only when they change once more.
- **Both return null** when the understanding changed since you read it. Ask again: a correction that lands while the companion is still thinking
  is not lost.

## Tell your events again as often as you like

An application that rebuilds itself from its events calls all of the above at every start. **The same act under the same id writes nothing**: no
second entry, no new revision, no strength gained, and nothing else aged. It answers with what the act made, which may have been corrected or given up since
(`Stands`).

- **A saying is its words, who said them and `source`.** Two people may say one sentence in one session, and one person may say it in two. The
  same person saying it twice in one place needs two sources. `by` is a name or id that does not change.
- **A companion's `source` is one act**: forming, changing or keeping an understanding. Two acts in one turn take two, such as `turn-9/a` and
  `turn-9/b`. Another companion may use the same ones.
- **A source that comes back with another result throws** `InvalidOperationException` and writes nothing. When a crash leaves you unsure whether
  a turn was finished, `FindAsync(source)` returns what it made, and the model need not be asked again.
- **A project's experience, and anything else you write through the engine, follows the engine's own rule**: the same text again is still one entry, and is
  strengthened.

## Limits

- **Only a stated source is marked.** An understanding that repeats the words and does not name them is never brought up. How well a model names
  the lines that moved it, or tells truly why, is not measured.
- **A new act, a recall and `ToReconsiderAsync` each read every understanding the companion holds.** That suits what one companion thinks of the
  people around it. It has not been timed on thousands.
- **One writer at a time for each companion.** The check that a source is new comes before the write, so two processes giving one source two results at
  the same moment could keep both. The same result twice is still one.
- **A reason is an entry of the companion's own.** One from a project or another companion is refused; write what this companion took from it.
- **Do not prune the task the words are kept in.** A pruned saying reads as erased, and everything that rested on it comes up.
- **Move the database file, not an export.** The way back is by entry id, and an import gives new ones.
- **About sixty lines is the most one understanding can rest on**: an engine keeps 2,000 characters of them, and refuses more.
- **Tasks keep memories apart; they are not permissions.** Code that holds the engine can read any task.
- **It needs this tree**, and is not a package: the released 3.5.3 packages cannot keep the same words twice.
