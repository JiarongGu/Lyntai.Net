using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Lyntai.Inference;

namespace Lyntai.Benchmarks;

/// <summary>Scripted parts for the walk. They sit where a provider sits and are sent what a reader is sent. None is a model, and nothing they
/// score is a result.</summary>
internal static partial class HandoverWalkStandIns
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The next read, given the question and what each read so far told; null to answer.</summary>
    internal delegate (string Tool, object Arguments)? Next(string question, IReadOnlyList<string> told);

    /// <summary>One entry as a reader sees it.</summary>
    private sealed record Seen(int Number, string Words, string Where, int Times);

    /// <summary>Scripts of reads. Each looks up the question as it was asked and goes on from what came back; none knows an answer.</summary>
    internal static readonly (string Name, Next Next)[] Paths =
    [
        ("lookup", (q, told) => told.Count == 0 ? Lookup(q) : null),
        ("wander", (q, told) => told.Count == 0 ? ("wander", new { words = q }) : null),
        ("lookup, wander from the first", (q, told) => told.Count switch
        {
            0 => Lookup(q),
            1 when Lines([told[0]]).Count > 0 => ("wander", new { from = 1 }),
            _ => null,
        }),
        ("lookup, retrace the first", (q, told) => told.Count switch
        {
            0 => Lookup(q),
            1 when Lines([told[0]]).Count > 0 => ("retrace", new { from = 1 }),
            _ => null,
        }),
        ("lookup, retrace each record", EachRecord),
    ];

    /// <summary>What the smoke's readers do on every arm: as much as the tools they were given allow.</summary>
    internal static readonly Next Steer = EachRecord;

    private static (string, object)? Lookup(string question) => ("lookup", new { words = question });

    private static (string, object)? EachRecord(string question, IReadOnlyList<string> told)
    {
        if (told.Count == 0) return Lookup(question);
        var records = Lines([told[0]]).DistinctBy(l => l.Where).ToList();
        return told.Count <= records.Count && told.Count < HandoverWalk.Reads ? ("retrace", new { from = records[told.Count - 1].Number }) : null;
    }

    /// <summary>Registers a scripted reader as a provider of its own behind the client a real one is asked through.</summary>
    internal static void Add(LyntaiBuilder builder, Next next, Func<string, IReadOnlyList<string>, string> finish) => builder
        .AddBridgeProvider(MemoryHandoverBench.StandIn, (request, _) => Task.FromResult(Reply(request, next, finish)))
        .AddTextClient("newcomer", c => c.UseCandidates(new ProviderCandidate(MemoryHandoverBench.StandIn)));

    /// <summary>The same behind a provider that takes tool calls natively and reports its input, counted here in letters.</summary>
    internal static void AddNative(LyntaiBuilder builder, Next next) => builder
        .AddBridgeProvider(MemoryHandoverBench.StandIn, (request, _) =>
        {
            var asked = Asked().Match(request.Messages.First(m => m.Role == "user").Content).Groups[1].Value;
            List<string> told = [.. request.Messages.Where(m => m.Role == "tool").Select(m => m.Content)];
            var usage = new TextUsage(request.Messages.Sum(m => (long)m.Content.Length), 1);
            return Task.FromResult(next(asked, told) is { } read
                ? new TextResponse("", ProviderVerdict.Ok, usage) { ToolCalls = [new($"call-{told.Count}", read.Tool, JsonSerializer.Serialize(read.Arguments, Json))] }
                : new TextResponse(Final("unknown", []), ProviderVerdict.Ok, usage));
        }, capabilities: new()
        {
            Accepts = [ProviderKinds.Text], Produces = [ProviderKinds.Text], Operations = [ProviderOperation.Complete], SupportsToolCalls = true, SupportsStreamingToolCalls = true,
        })
        .AddTextClient("newcomer", c => c.UseCandidates(new ProviderCandidate(MemoryHandoverBench.StandIn)));

    private static TextResponse Reply(TextRequest request, Next next, Func<string, IReadOnlyList<string>, string> finish)
    {
        var asked = Asked().Match(request.Messages.First(m => m.Role == "user").Content).Groups[1].Value;
        List<string> told = [.. request.Messages.Select(m => Returned().Match(m.Content)).Where(m => m.Success).Select(m => m.Groups[1].Value)];
        var tools = request.Messages[0] is { Role: "system" } system ? system.Content : "";
        // a tool this arm does not hold ends the walk, as it would for a reader that keeps to the roster
        if (tools.Length > 0 && next(asked, told) is { } read && tools.Contains($"\n- {read.Tool}:"))
            return new(JsonSerializer.Serialize(new { tool = read.Tool, arguments = read.Arguments }, Json), ProviderVerdict.Ok);
        return new(tools.Length > 0 ? $"{{\"final\":{finish(asked, told)}}}" : finish(asked, told), ProviderVerdict.Ok);
    }

    internal static string Final(string answer, IEnumerable<int> from) => JsonSerializer.Serialize(new { answer, from }, Json);

    /// <summary>One that answers just what the entries in front of it allow, one that knows the answers and shows nothing for them, one that never
    /// answers and one that is always wrong. They hold the key: they try the grader, and measure nobody.</summary>
    internal static readonly (string Name, string Vendor, Func<HandoverWalkCorpus, string, IReadOnlyList<string>, string> Finish)[] Readers =
    [
        ("from-entries", "stand-in one", (corpus, asked, told) =>
        {
            var question = Of(corpus, asked);
            var numbers = Numbers(corpus, told);
            if (question.Shown.FirstOrDefault(s => s.All(numbers.ContainsKey)) is { } shown) return Final(string.Join(", ", question.Ask.Gold), shown.Select(i => numbers[i]).Distinct());
            var near = question.Ask.Traps.Concat(question.Ask.Evidence).Where(numbers.ContainsKey).ToList();
            return near.Count > 0 && question.Ask.Decoys.Count > 0 ? Final(question.Ask.Decoys[0].Answer, near.Select(i => numbers[i])) : Final("unknown", []);
        }),
        ("shows-nothing", "stand-in two", (corpus, asked, _) => Final(string.Join(", ", Of(corpus, asked).Ask.Gold is { Count: > 0 } gold ? gold : ["unknown"]), [])),
        ("silent", "stand-in three", (_, _, _) => Final("unknown", [])),
        ("careless", "stand-in four", (corpus, asked, _) => Final(Of(corpus, asked).Ask.Decoys is [var decoy, ..] ? decoy.Answer : "42 2020-01-01", [1])),
    ];

    private static HandoverWalkQuestion Of(HandoverWalkCorpus corpus, string asked) => corpus.Questions.Single(q => q.Ask.Text == asked);

    private static List<Seen> Lines(IReadOnlyList<string> told) => [.. told.SelectMany(t => t.Split('\n')).Select(l => Line().Match(l)).Where(m => m.Success)
        .Select(m => new Seen(int.Parse(m.Groups[1].Value), m.Groups[2].Value, m.Groups[3].Value, m.Groups[4].Success ? int.Parse(m.Groups[4].Value) : 1))];

    /// <summary>The number each corpus entry was shown under, told by its words alone.</summary>
    private static Dictionary<string, int> Numbers(HandoverWalkCorpus corpus, IReadOnlyList<string> told)
    {
        var numbers = new Dictionary<string, int>();
        foreach (var line in Lines(told))
            foreach (var note in corpus.Notes.Where(n => n.Entry == line.Words && line.Where.Split("; ").Contains(n.Where) && !numbers.ContainsKey(n.Id)).Take(line.Times).ToList())
                numbers.Add(note.Id, line.Number);
        return numbers;
    }

    [GeneratedRegex(@"^(?:Question: |问题：)(.+)$", RegexOptions.Multiline)] private static partial Regex Asked();
    [GeneratedRegex(@"\ATool ""\w+"" returned:\n(.*)\z", RegexOptions.Singleline)] private static partial Regex Returned();
    [GeneratedRegex(@"^\[(\d+)\] (.+) <([^<>]+)>(?:\D+(\d+) \D+)?$")] private static partial Regex Line();
}

/// <summary>The walk's half of <c>--handover check</c>, which needs no store, and of <c>--handover smoke</c>, which reads one.</summary>
internal static class HandoverWalkChecks
{
    /// <summary>How a history is built, whatever it says: entries by where they came from and questions by kind.</summary>
    private static string Shape(IEnumerable<string> sources, IEnumerable<string> kinds) =>
        string.Join(" ", sources.CountBy(s => s).Select(c => c.Value).Order()) + " | " + string.Join(" ", kinds.CountBy(k => k).OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => $"{c.Key}={c.Value}"));

    internal static void Run(Action<bool, string> check)
    {
        var corpus = HandoverWalkCorpus.Build();
        Corpus(corpus, check);
        Support(check);
        Tokens(check);
        Bar(corpus, check);
        Console.WriteLine($"walk corpus {corpus.Digest}, protocol {HandoverWalk.Protocol}: {corpus.Notes.Select(n => n.Matter).Distinct().Count()} matters, {corpus.Notes.Count} entries in " +
            $"{corpus.Notes.Select(n => n.Record).Distinct().Count()} records, {corpus.Answerable} answerable questions and {corpus.Questions.Count - corpus.Answerable} with no answer");
        Console.WriteLine("  " + string.Join("  ", corpus.Questions.CountBy(q => q.Ask.Kind).Select(k => $"{k.Key} {k.Value}")));
    }

    private static void Corpus(HandoverWalkCorpus corpus, Action<bool, string> check)
    {
        check(corpus.Digest == HandoverWalkCorpus.Build().Digest, "walk: two builds agree");
        var matters = corpus.Notes.GroupBy(n => n.Matter).ToList();
        var shapes = matters.Select(m => Shape(m.Select(n => n.Where), corpus.Questions.Where(q => q.Matter == m.Key).Select(q => q.Ask.Kind))).ToList();
        check(matters.Count == 5 && shapes.Distinct().Count() == 5, "walk: two matters are built alike");
        var before = HandoverCorpus.Build();
        check(before.Select(h => Shape(h.Items.Select(i => i.Channel.ToString()), h.Questions.Select(q => q.Kind))).Distinct().Count() == 1, "the shape no longer tells six of one plan from five of their own");
        // independent of the six: nobody and nothing of theirs is here
        var people = before.SelectMany(h => h.Items.Select(i => i.Speaker).Concat(h.Story.People)).ToHashSet();
        var said = before.SelectMany(h => h.Items.Select(i => i.Text)).ToHashSet();
        check(corpus.Notes.All(n => !people.Contains(n.Who) && !said.Contains(n.Words)), "walk: a person or an entry of the six histories is used again");
        check(corpus.Questions.Select(q => q.Ask.Text).Distinct().Count() == corpus.Questions.Count, "walk: a question is asked twice");
        foreach (var record in corpus.Notes.GroupBy(n => n.Record))
            check(record.Zip(record.Skip(1)).All(p => p.First.Date <= p.Second.Date) && !Regex.IsMatch(record.Key, "[<>]"), $"{record.Key}: a record runs backwards, or its name would break a line");
        check(corpus.Notes.GroupBy(n => n.Entry).Any(g => g.Count() == 2), "walk: no day holds one event twice in the same words");
        check(corpus.Notes.Zip(corpus.Notes.Skip(1)).Count(p => p.First.Matter != p.Second.Matter) > corpus.Notes.Count / 2, "walk: the matters do not run beside each other");
        check(corpus.Notes.GroupBy(n => n.Record).Any(r => r.Count() > HandoverWalkMemory.RetraceItems), "walk: no record is longer than one retrace");

        foreach (var q in corpus.Questions)
        {
            var (ask, shown) = (q.Ask, q.Shown.SelectMany(s => s).ToHashSet());
            check(shown.Concat(ask.Traps).All(i => corpus.ById.TryGetValue(i, out var n) && n.Matter == q.Matter) && !ask.Traps.Any(shown.Contains), $"{ask.Id}: an entry of no such matter, or one that both shows the answer and only seems to");
            check(ask.Traps.Count > 0, $"{ask.Id}: nothing near it to be misled by");
            check(ask.Answerable == q.Shown.Count > 0 && ask.Decoys.Count > 0 == ask.Answerable, $"{ask.Id}: an answer nothing shows, or a question with an answer and no mistake to make");
            check(ask.Gold.All(g => !Whole(HandoverWalk.Frame(ask.Text, ask.Form, q.Chinese, HandoverWalk.Free), g) || ask is { Kind: "repeat", Form: HandoverForm.Number }), $"{ask.Id}: '{string.Join(", ", ask.Gold)}' can be read off the question");
            foreach (var decoy in ask.Decoys)
                check(HandoverGrading.Grade(ask, decoy.Answer) == new HandoverGrade(HandoverOutcome.Wrong, decoy.Mistake), $"{ask.Id}: '{decoy.Answer}' is not graded {decoy.Mistake} but {HandoverGrading.Grade(ask, decoy.Answer)}");
            if (!ask.Answerable)
            {
                check(HandoverGrading.Grade(ask, "42").Mistake == "made-up" && HandoverGrading.Grade(ask, "unknown").Outcome == HandoverOutcome.Unknown, $"{ask.Id}: something made up passes");
                continue;
            }
            check(HandoverGrading.Grade(ask, string.Join(", ", ask.Gold)).Outcome == HandoverOutcome.Right, $"{ask.Id}: its own answer is not right");
            // a typed answer stands in an entry of every set that shows it, and an entry that says it elsewhere is known of
            if (ask.Form is HandoverForm.Text || (!ask.Labelled && ask.Form is HandoverForm.Date) || ask is { Form: HandoverForm.Number, Kind: "which-time" or "change" or "joined" } && !Counts(q))
            {
                check(q.Shown.All(s => s.Any(i => Whole(corpus.ById[i].Words, ask.Gold[0]))), $"{ask.Id}: no entry that shows it says '{ask.Gold[0]}'");
                var elsewhere = corpus.Notes.Where(n => n.Matter == q.Matter && !shown.Contains(n.Id) && !ask.Traps.Contains(n.Id) && Whole(n.Words, ask.Gold[0])).Select(n => n.Id).ToList();
                check(elsewhere.Count == 0 || Everyday.Contains(ask.Id), $"{ask.Id}: {string.Join(" ", elsewhere)} say '{ask.Gold[0]}' too");
            }
        }

        // a count is read off how many entries there are, so no entry need say it
        static bool Counts(HandoverWalkQuestion q) => HandoverWalkStories.All.Single(m => m.Id == q.Matter).Asks.Single(a => a.Text == q.Ask.Text).Take == HandoverTake.Count;
        static bool Whole(string text, string value) => Regex.IsMatch(text, $"(?<![A-Za-z0-9-]){Regex.Escape(value)}(?![A-Za-z0-9-])", RegexOptions.IgnoreCase);
    }

    /// <summary>Questions whose answer is an everyday word of their matter, as their <see cref="HandoverAsk.Common"/> says.</summary>
    private static readonly HashSet<string> Everyday =
        [.. HandoverWalkStories.All.SelectMany(m => m.Asks.Select((a, i) => (Id: $"{m.Id}-{i + 1:00}", a.Common)).Where(a => a.Common).Select(a => a.Id))];

    // a question of the check's own, so nothing here leans on the corpus: two entries show "11", a third says "19"
    private static readonly HandoverWalkQuestion Asked = new("m", false,
        new("m-01", "which-time", "?", HandoverForm.Number, ["11"], [new("19", "wrong-time")], ["a", "b"], ["c"], false), [["a", "b"], ["z"]]);

    private static HandoverWalkRecord Walk(string reply, params HandoverWalkLine[] lines) => new("m-01", HandoverWalk.Free, "p", reply, null, null, [], [], lines, 0);

    private static void Support(Action<bool, string> check)
    {
        HandoverWalkLine[] lines = [new(1, ["a"], false), new(2, ["b"], false), new(3, ["c"], false), .. Enumerable.Range(4, 5).Select(n => new HandoverWalkLine(n, [$"x{n}"], false))];
        void Is(string reply, HandoverOutcome outcome, string? mistake, string what, params HandoverWalkLine[] shown)
        {
            var got = HandoverWalkGrading.Grade(Asked, Walk(reply, shown.Length == 0 ? lines : shown));
            check(got.Grade == new HandoverGrade(outcome, mistake), $"walk: {what}: {got.Grade}, not {outcome} {mistake}");
        }
        Is("""{"answer":"11","from":[1,2]}""", HandoverOutcome.Right, null, "a right answer that names what shows it");
        Is("""Here: {"answer":11,"from":["[2]","1"]}""", HandoverOutcome.Right, null, "numbers written another way");
        Is("""{"answer":"5","from":[3]} no: {"answer":"11","from":[1,2]}""", HandoverOutcome.Right, null, "the last of two answers");
        Is("""{"answer":"11","from":[1,2,3,4]}""", HandoverOutcome.Right, null, "two entries more than it needs");
        Is("""{"answer":"11"}""", HandoverOutcome.Unsupported, "nothing-named", "a right answer that names nothing");
        Is("""{"answer":"11","from":[2]}""", HandoverOutcome.Unsupported, "part-of-it", "a right answer that names half of it");
        Is("""{"answer":"11","from":[3]}""", HandoverOutcome.Unsupported, "other-entries", "a right answer resting on an entry that does not show it");
        Is("""{"answer":"11","from":[1,2,9]}""", HandoverOutcome.Unsupported, "never-shown", "an entry nobody showed it");
        Is("""{"answer":"11","from":[1,2,3,4,5]}""", HandoverOutcome.Unsupported, "everything-named", "naming whatever was read");
        Is("""{"answer":"19","from":[1,2]}""", HandoverOutcome.Wrong, "wrong-time", "a wrong answer beside the right entries");
        Is("""{"answer":"unknown","from":[]}""", HandoverOutcome.Unknown, null, "not knowing");
        Is("I would rather not say.", HandoverOutcome.Invalid, "missing", "a reply with no answer in it");
        Is("""{"answer":"11","from":[1]}""", HandoverOutcome.Right, null, "another entry that shows it by itself", new HandoverWalkLine(1, ["z"], false));
        Is("""{"answer":"11","from":[1]}""", HandoverOutcome.Right, null, "a refinement condensed from what shows it", new HandoverWalkLine(1, ["a", "b", "c"], true));
        check(HandoverWalkGrading.Grade(Asked, Walk("""{"answer":"11","from":[1]}""", new HandoverWalkLine(1, ["a", "b"], true))).Refined &&
            !HandoverWalkGrading.Grade(Asked, Walk("""{"answer":"11","from":[1,2]}""", lines)).Refined, "walk: support through a refinement is not told apart");
        check(HandoverWalkGrading.Grade(Asked, Walk("", lines)) is { Reached: true, Misled: false } && HandoverWalkGrading.Grade(Asked, Walk("", lines[1..])) is { Reached: false, Misled: true } &&
            HandoverWalkGrading.Grade(Asked, Walk("", lines[3..])) is { Reached: false, Misled: false }, "walk: what was in hand is misread");
    }

    private static void Tokens(Action<bool, string> check)
    {
        static HandoverWalkCall Call(long? input, int carried) => new(input, 0, 5, null, 1, carried);
        static HandoverWalkRecord Of(params HandoverWalkCall[] calls) => Walk("") with { Calls = calls, Steps = [new("lookup", "{}", "one two"), new("retrace", "{}", "three four five")] };
        int Words(string text) => text.Split(' ').Length;
        var walk = Of(Call(100, 0), Call(130, 1), Call(190, 2));
        check(HandoverTokens.Reported(walk, wholeInput: true) == 120, "walk: memory tokens are what each later call held above the first");
        check(HandoverTokens.Counted(walk, Words) == 7, "walk: a read is not paid for again by every call that carries it");
        check(HandoverTokens.Reported(walk, wholeInput: false) is null, "walk: a part of the input is passed off as the whole");
        check(HandoverTokens.Reported(Of(Call(100, 0), Call(null, 1)), true) is null, "walk: a figure nobody reported became a number");
        check(HandoverTokens.Reported(Of(Call(100, 0), Call(100, 1)), true) is null, "walk: a read that cost nothing is believed");
        check(HandoverTokens.Reported(Of(Call(100, 0), Call(130, 1) with { CacheRead = 900 }), true) is null, "walk: an input smaller than what was read from the cache is taken for the whole");
        check(HandoverTokens.Reported(Of(Call(100, 0)), true) == 0, "walk: nothing read costs something");
        check(HandoverTokens.Reported(Of(Call(100, 0), Call(110, 0), Call(130, 1)), true) == 30, "walk: a reply sent back for its shape is charged to memory");
        check(!HandoverTokens.WholeInput("claude-cli") && !HandoverTokens.WholeInput(MemoryHandoverBench.StandIn), "walk: a maker that reports a part is taken at its word");
        check(HandoverTokens.Choose([walk], true, Words, "t").By == "as its maker reported" && HandoverTokens.Choose([walk], false, Words, "t") is { Of: not null, By: "as t counts, not as billed" } &&
            HandoverTokens.Choose([walk], false, null, null).Of is null, "walk: a comparison does not say who counted");
    }

    private static void Bar(HandoverWalkCorpus corpus, Action<bool, string> check)
    {
        var asked = corpus.Questions.Where(q => q.Ask.Answerable).ToList();
        var spread = asked.GroupBy(q => q.Matter).SelectMany(g => g.Select((q, i) => (q, i))).OrderBy(p => p.i).Select(p => p.q).ToList();
        HandoverReader Reader(string vendor, bool standIn, params (string Arm, int Right, HandoverOutcome Else)[] arms) => new(vendor, vendor, "m", standIn,
            [.. arms.SelectMany(a => spread.Select((q, i) => new HandoverRow(a.Arm, q.Matter, q.Ask, new(i < a.Right ? HandoverOutcome.Right : a.Else))))]);
        (string, int, HandoverOutcome)[] Runs(int free, HandoverOutcome other = HandoverOutcome.Unknown) => [("none", 0, HandoverOutcome.Unknown), ("lookup", 14, HandoverOutcome.Unknown), ("free", free, other)];
        string? Of(params HandoverReader[] readers) => HandoverWalkBar.Recommend(readers, corpus.Answerable).Arm;
        check(Of(Reader("a", false, Runs(26)), Reader("b", false, Runs(26))) == "free", "walk: a clear gain does not move the recommendation");
        check(Of(Reader("a", false, Runs(16)), Reader("b", false, Runs(26))) == "lookup", "walk: a gain one vendor shows counts");
        check(Of(Reader("a", false, Runs(14, HandoverOutcome.Unsupported)), Reader("b", false, Runs(14, HandoverOutcome.Unsupported))) == "lookup", "walk: right answers nothing shows count as gained");
        check(Of(Reader("a", true, Runs(26)), Reader("b", true, Runs(26))) is null && Of(Reader("a", false, Runs(26))) is null, "walk: stand-ins or one vendor carry a verdict");

        string[] dreams = ["dream-1", "dream-2", "dream-3"];
        HandoverDream Dreamt(int right, Func<string, string, double>? tokens) =>
            HandoverWalkBar.Dream(Reader("a", false, [("free", 26, HandoverOutcome.Unknown), .. dreams.Select(d => (d, right, HandoverOutcome.Unknown))]), dreams, tokens, 5);
        double Less(string arm, string matter) => arm == "free" ? 2000 : 1500;
        check(Dreamt(26, Less).Meets, "walk: the same answers from a quarter fewer tokens do not meet D398's rule");
        check(!Dreamt(26, (_, _) => 2000).Meets && !Dreamt(20, Less).Meets, "walk: no fewer tokens, or fewer right answers, meet it");
        check(Dreamt(26, null) is { Meets: false, Missing: [var why] } && why.Contains("tokens"), "walk: a verdict per token without a count of tokens");
    }

    // ---- over a real store

    /// <summary>The three reads as a newcomer meets them.</summary>
    internal static async Task ReadsAsync(HandoverWalkCorpus corpus, Func<string> path, Action<bool, string> check)
    {
        async Task<List<HandoverWalkRecord>> Walks(HandoverWalkMemory memory, HandoverWalkStandIns.Next next, params string[] questions)
        {
            await using var host = MemoryHandoverWalkBench.Host(b => HandoverWalkStandIns.Add(b, next, (_, _) => HandoverWalkStandIns.Final("unknown", [])));
            var client = MemoryHandoverWalkBench.Newcomer(host);
            var walks = new List<HandoverWalkRecord>();
            foreach (var id in questions) walks.Add(await HandoverWalk.RunAsync(client, memory, corpus, corpus.Questions.Single(q => q.Ask.Id == id), HandoverWalk.Free));
            return walks;
        }
        static async Task<Exception?> Record(Func<Task> act)
        {
            try { await act(); return null; }
            catch (Exception thrown) { return thrown; }
        }
        static string Told(IEnumerable<HandoverWalkRecord> walks) => string.Join("\n--\n", walks.SelectMany(w => w.Steps).Select(s => s.Told));
        string[] all = [.. corpus.Questions.Select(q => q.Ask.Id)];

        using var memory = await HandoverWalkMemory.WriteAsync(path(), corpus);
        var first = Told(await Walks(memory, HandoverWalkStandIns.Steer, all));
        check(first == Told(await Walks(memory, HandoverWalkStandIns.Steer, all)), "walk: reading changed what is read next");
        using (var again = await HandoverWalkMemory.WriteAsync(path(), corpus))
            check(first == Told(await Walks(again, HandoverWalkStandIns.Steer, all)), "walk: two memories of one corpus read differently");

        // the bar has to be one a reader could clear: were every answer as good as what was in hand, the record would have to win by enough
        async Task<IEnumerable<HandoverRow>> InHand(string arm, HandoverWalkStandIns.Next next) => (await Walks(memory, next, all)).Zip(corpus.Questions, (walk, q) =>
            new HandoverRow(arm, q.Matter, q.Ask, new(HandoverWalkGrading.Grade(q, walk).Reached ? HandoverOutcome.Right : HandoverOutcome.Unknown)));
        var perfect = new HandoverReader("perfect", "nobody", "m", true,
            [.. await InHand(HandoverWalk.Lookup, HandoverWalkStandIns.Paths[0].Next), .. await InHand(HandoverWalk.Free, HandoverWalkStandIns.Steer)]);
        var best = HandoverBar.Compare(perfect, HandoverWalk.Free, HandoverWalk.Lookup);
        check(best.Clears, $"walk: no reader could clear the bar: +{best.Gained} -{best.Lost} of {best.Questions}, {BenchStats.Format(best.P)}");

        // a retrace is one record and no neighbour of it, oldest first, cut at its ends
        var log = (await Walks(memory, (_, told) => told.Count switch
        {
            0 => ("lookup", new { words = "Shaft seal weeping" }), 1 => ("retrace", new { from = "[1]" }), _ => null,
        }, "ferry-01"))[0];
        var opened = (await memory.RetraceAsync((await memory.LookupAsync("Shaft seal weeping")).Items[0]));
        var ids = opened.Items.SelectMany(memory.Originals).ToList();
        check(ids.All(i => corpus.ById[i].Record == "ferry/engine-room log") && ids.SequenceEqual(ids.Order(StringComparer.Ordinal)), $"walk: a retrace left its record or its order: {string.Join(" ", ids)}");
        check(ids.Count == HandoverWalkMemory.RetraceItems && opened is { Before: false, After: true } && log.Steps[1].Told.Contains("goes on after"), "walk: a record cut short does not say so");
        check(ids.Contains("f12") && ids.Contains("f13") && log.Lines.Count(l => l.Ids.Any(i => i is "f12" or "f13")) == 2, "walk: two happenings in the same words became one");
        check(log.Steps[1].Told.Contains("[1] (shown above)") && log.Lines.Select(l => l.Number).SequenceEqual(Enumerable.Range(1, log.Lines.Count)), "walk: an entry is told twice, or its number moved");
        var around = await memory.WanderAsync((await memory.LookupAsync("Shaft seal weeping")).Items[0]);
        check(around.Items.SelectMany(memory.Originals).Any(i => corpus.ById[i].Matter != "ferry"), "walk: a wander sees only the entry's own matter");

        // what a reader gets wrong it is told, and it may go on; what it is out of, it is told too
        var clumsy = (await Walks(memory, (_, told) => told.Count switch
        {
            0 => ("retrace", new { from = 7 }), 1 => ("lookup", new { query = "x" }), 2 => ("wander", new { }), < 8 => ("lookup", new { words = "zzyzx" }), _ => null,
        }, "ferry-01"))[0];
        check(clumsy.Steps.Take(3).All(s => s.Told.StartsWith("error:", StringComparison.Ordinal)) && clumsy.Steps[3].Told.StartsWith("Nothing was found", StringComparison.Ordinal), "walk: a read that cannot be made is not refused, or an empty one not said to be");
        check(clumsy.Steps.Count == 8 && clumsy.Steps.Skip(HandoverWalk.Reads).All(s => s.Told.Contains("no reads are left")) && clumsy.Reply.Contains("unknown"), "walk: the reads have no end, or their end leaves no answer");
        check(clumsy.Calls.Select(c => c.Carried).SequenceEqual(Enumerable.Range(0, 9)) && clumsy.Calls.All(c => c.Input is null), "walk: a call is not written down with what it carried, or was given tokens nobody reported");
        // a maker with tool calls of its own is told the same, and what it reports comes to exactly what was read
        await using (var host = MemoryHandoverWalkBench.Host(b => HandoverWalkStandIns.AddNative(b, HandoverWalkStandIns.Steer)))
            foreach (var question in corpus.Questions)
            {
                var walk = await HandoverWalk.RunAsync(MemoryHandoverWalkBench.Newcomer(host), memory, corpus, question, HandoverWalk.Free);
                var prompted = (await Walks(memory, HandoverWalkStandIns.Steer, question.Ask.Id))[0];
                check(walk.Transport == "Native" && prompted.Transport == "Prompt" && walk.Steps.Select(s => s.Told).SequenceEqual(prompted.Steps.Select(s => s.Told)), $"{question.Ask.Id}: tool calls of its own changed what a reader is told");
                check(HandoverTokens.Reported(walk, wholeInput: true) == HandoverTokens.Counted(walk, t => t.Length), $"{question.Ask.Id}: {HandoverTokens.Reported(walk, true)} reported for {HandoverTokens.Counted(walk, t => t.Length)} read");
            }
        var gone = await HandoverWalkMemory.WriteAsync(path(), corpus);
        gone.Dispose();
        check(await Record(() => Walks(gone, HandoverWalkStandIns.Steer, "ferry-01")) is not null, "walk: a memory that fell away is graded as a reader that found nothing");
        var endless = (await Walks(memory, (_, _) => ("lookup", new { words = "pump" }), "ferry-01"))[0];
        check(HandoverWalkGrading.Grade(corpus.Questions.Single(q => q.Ask.Id == "ferry-01"), endless).Grade.Outcome == HandoverOutcome.Invalid, "walk: a reader that never answers is graded as one that did");
    }

    /// <summary>That a walk's grade is what its stand-in was built to earn, on every arm.</summary>
    internal static void Pipeline(HandoverWalkCorpus corpus, IReadOnlyList<MemoryHandoverWalkBench.Graded> graded, Action<bool, string> check)
    {
        foreach (var reader in graded)
        foreach (var arm in reader.Walks.GroupBy(w => w.Walk.Arm))
        {
            var asked = arm.Where(w => w.Question.Ask.Answerable).ToList();
            int Count(HandoverOutcome o) => asked.Count(w => w.Grade.Grade.Outcome == o);
            var what = $"walk {reader.Reader.Name} {arm.Key}";
            check(arm.Count() == corpus.Questions.Count, $"{what}: {arm.Count()} of {corpus.Questions.Count} asked");
            switch (reader.Reader.Name)
            {
                case "from-entries":
                    check(Count(HandoverOutcome.Right) == asked.Count(w => w.Grade.Reached), $"{what}: right is not what was shown");
                    check(Count(HandoverOutcome.Unsupported) == 0 && Count(HandoverOutcome.Invalid) == 0, $"{what}: an answer that names its entries is not taken");
                    break;
                case "shows-nothing": check(Count(HandoverOutcome.Unsupported) == asked.Count, $"{what}: an answer that shows nothing passed"); break;
                case "silent": check(Count(HandoverOutcome.Unknown) == asked.Count, $"{what}: silence was not read as unknown"); break;
                default: check(Count(HandoverOutcome.Wrong) == asked.Count && arm.Where(w => !w.Question.Ask.Answerable).All(w => w.Grade.Grade.Mistake == "made-up"), $"{what}: carelessness was not read as wrong"); break;
            }
            if (arm.Key == HandoverWalk.None) check(arm.All(w => w.Walk.Steps.Count == 0 && !w.Grade.Reached), $"{what}: something was handed over");
            if (arm.Key == HandoverWalk.Lookup) check(arm.All(w => w.Walk.Steps.All(s => s.Tool == "lookup")), $"{what}: a read it was not given was made");
            if (arm.Key == HandoverWalk.Free) check(arm.Any(w => w.Walk.Steps.Any(s => s.Tool == "retrace")), $"{what}: nobody retraced");
        }
        check(graded.Any(g => g.Walks.Any(w => w.Walk.Arm == "dream-1" && w.Walk.Lines.Any(l => l.Refined))), "walk: no refinement was shown");
        check(graded.All(g => g.Walks.Where(w => w.Walk.Arm == "dream-1").SelectMany(w => w.Walk.Lines).Where(l => l.Refined).All(l => l.Ids.Count > 1)), "walk: a refinement lost the originals it was condensed from");
        check(HandoverWalkBar.Recommend([.. graded.Select(g => g.Reader)], corpus.Answerable).Arm is null, "walk: a stand-in carried a verdict");
    }
}
