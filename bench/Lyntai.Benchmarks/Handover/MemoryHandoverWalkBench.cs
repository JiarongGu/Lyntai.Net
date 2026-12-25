using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using Lyntai.Inference;
using Lyntai.Memory;
using Microsoft.Extensions.DependencyInjection;
using static Lyntai.Benchmarks.MemoryHandoverBench;

namespace Lyntai.Benchmarks;

/// <summary><c>--handover walk-&lt;paths|dream|read|grade&gt;</c>: the newcomer is handed no packet. It reads the memory itself, one question at
/// a time, and names the entries its answer rests on. See this folder's README.md §A walk the newcomer directs.</summary>
internal static class MemoryHandoverWalkBench
{
    private const string DefaultSet = "devtools/_handover/walk-1";

    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>What a set's walks were asked: records of another corpus or another wording are refused.</summary>
    private sealed record Manifest(string Corpus, string Protocol);

    private sealed record ReaderCard(string Vendor, string Model, string Provider, bool StandIn = false);

    private sealed record Dream(string Corpus, int Generation, long Book, string Provider, string? Model, bool StandIn, int Calls, long? InputTokens,
        long? OutputTokens, double? CostUsd, double Milliseconds, int Rejected, IReadOnlyDictionary<string, int> Changes);

    /// <summary>One reader's graded walks.</summary>
    internal sealed record Graded(HandoverReader Reader, IReadOnlyList<(HandoverWalkQuestion Question, HandoverWalkRecord Walk, HandoverWalkGrade Grade)> Walks);

    internal static async Task<int> RunAsync(string verb, string[] args)
    {
        string? Value(string flag) => Array.IndexOf(args, flag) is >= 0 and var at && at + 1 < args.Length ? args[at + 1] : null;
        string Need(string flag) => Value(flag) ?? throw new ArgumentException($"{flag} needs a value.");
        var set = Value("--set") ?? DefaultSet;
        var tokenizer = Value("--tokenizer");
        switch (verb)
        {
            case "walk-paths": return await PathsAsync(args, tokenizer);
            case "walk-smoke": return await SmokeAsync();
            case "walk-dream":
                if (Need("--provider") == StandIn) throw new ArgumentException("A stand-in dreams only in 'smoke'.");
                await DreamAsync(set, Need("--provider"), Need("--model"));
                return 0;
            case "walk-read":
                if (Need("--provider") == StandIn) throw new ArgumentException("A stand-in reads only in 'smoke'.");
                var card = new ReaderCard(Need("--vendor"), Need("--model"), Need("--provider"));
                await ReadAsync(set, Need("--reader"), card, b => Client(b, "newcomer", card.Provider, card.Model), Value("--arm"));
                return 0;
            case "walk-grade":
                await GradeAsync(set, args, tokenizer, args.Contains("--show"));
                return 0;
            default: throw new ArgumentException($"No such walk: {verb}.");
        }
    }

    // ---- the reads alone, by scripts that see what a reader sees

    /// <summary>What each script of reads puts in hand and what that costs. It measures the library's three reads, and no reader.</summary>
    private static async Task<int> PathsAsync(string[] args, string? tokenizer)
    {
        var corpus = HandoverWalkCorpus.Build();
        var count = Counter(tokenizer);
        var results = new BenchResults("handover-walk", "evidence-in-hand", args);
        var told = new List<string>();
        using var memory = await HandoverWalkMemory.WriteAsync(Scratch(), corpus);
        Console.WriteLine($"SCRIPTED READS, NO READER: what the three reads put in hand, never what anybody answers.\ncorpus {corpus.Digest}, protocol {HandoverWalk.Protocol}: " +
            $"{corpus.Notes.Count} entries written in {memory.WriteMilliseconds:F0} ms, {corpus.Answerable} questions with an answer and {corpus.Questions.Count - corpus.Answerable} without");
        Console.WriteLine($"tokens: {(count is null ? "unknown, name a tokenizer's folder with --tokenizer" : $"counted by {Named(tokenizer)}, for every call that carried them")}; " +
            $"all {corpus.Notes.Count} entries at once would be {Figure(count is null ? null : corpus.Notes.Sum(n => (long)count(n.Entry)))}\n");
        Console.WriteLine($"  {"reads",-32}{"all/trap/none",14}{"reads",7}{"entries",9}{"tokens",9}{"a question",12}  by kind, all of asked");
        foreach (var (name, next) in HandoverWalkStandIns.Paths)
        {
            await using var host = Host(b => HandoverWalkStandIns.Add(b, next, (_, _) => HandoverWalkStandIns.Final("unknown", [])));
            var client = Newcomer(host);
            var walks = new List<(HandoverWalkQuestion Question, HandoverWalkRecord Walk, HandoverWalkGrade Grade)>();
            foreach (var question in corpus.Questions)
            {
                var walk = await HandoverWalk.RunAsync(client, memory, corpus, question, HandoverWalk.Free);
                walks.Add((question, walk, HandoverWalkGrading.Grade(question, walk)));
                told.AddRange(walk.Steps.Select(s => s.Told));
            }
            var asked = walks.Where(w => w.Question.Ask.Answerable).ToList();
            foreach (var (question, walk, grade) in asked) results.Add(name, question.Ask.Id, grade.Reached, page: walk.Steps.Select(s => s.Told));
            var all = asked.Count(w => w.Grade.Reached);
            long? tokens = count is null ? null : asked.Sum(w => HandoverTokens.Counted(w.Walk, count));
            Console.WriteLine($"  {name,-32}{$"{all}/{asked.Count(w => w.Grade.Misled)}/{asked.Count(w => !w.Grade.Reached && !w.Grade.Misled)}",14}{asked.Sum(w => w.Walk.Steps.Count),7}" +
                $"{asked.Sum(w => w.Walk.Lines.Count),9}{Figure(tokens),9}{Figure(tokens / asked.Count),12}  {ByKind(asked, w => w.Grade.Reached)}");
        }
        Console.WriteLine($"\nwhat every read said, hashed: {BenchResults.Fingerprint(told)}");
        await results.WriteAsync();
        return 0;
    }

    // ---- a dream to read through

    private static string DreamFile(string set, int generation, string extension) => Path.Combine(set, "dreams", $"dream-{generation}{extension}");

    private static async Task DreamAsync(string set, string provider, string? model)
    {
        var corpus = Open(set);
        var generation = Enumerable.Range(1, 99).First(g => !File.Exists(DreamFile(set, g, ".json")));
        var path = DreamFile(set, generation, ".db");
        HandoverPackets.Remembered.Forget(path);   // what a dream that failed left behind; a finished one has its .json
        using var memory = await HandoverWalkMemory.WriteAsync(path, corpus, keep: true, b => Client(b, HandoverPackets.Dreaming.ClientName, provider, model));
        var (book, dreamt, milliseconds) = await memory.DreamAsync();
        long? Sum(Func<TextUsage, long> of) => HandoverTokens.WholeInput(provider) && dreamt.Calls.All(c => c.Usage is not null) ? dreamt.Calls.Sum(c => of(c.Usage!)) : null;
        Store(DreamFile(set, generation, ".json"), new Dream(corpus.Digest, generation, book, provider, model, provider == StandIn, dreamt.Calls.Length,
            Sum(u => u.InputTokens), dreamt.Calls.All(c => c.Usage is not null) ? dreamt.Calls.Sum(c => c.Usage!.OutputTokens) : null,
            dreamt.Calls.All(c => c.Usage?.CostUsd is not null) ? dreamt.Calls.Sum(c => c.Usage!.CostUsd) : null, Round(milliseconds),
            dreamt.Calls.Sum(c => c.Rejected), dreamt.Changes.CountBy(c => c.Kind).ToDictionary()));
        Console.WriteLine($"dream-{generation}: {dreamt.Calls.Length} calls, {dreamt.Changes.Length} changes in {milliseconds / 1000:F1} s");
    }

    private static List<Dream> Dreams(string set, string corpus)
    {
        List<Dream> dreams = [.. Enumerable.Range(1, 99).Select(g => DreamFile(set, g, ".json")).TakeWhile(File.Exists).Select(Load<Dream>)];
        return dreams.All(d => d.Corpus == corpus) ? dreams : throw new InvalidDataException("A dream was made from another corpus.");
    }

    // ---- a newcomer's walks

    internal static ITextClient Newcomer(ServiceProvider host) => host.GetRequiredService<ITextClientFactory>().Get("newcomer");

    internal static ServiceProvider Host(Action<LyntaiBuilder> add)
    {
        var services = new ServiceCollection();
        services.AddLyntai(add);
        return services.BuildServiceProvider();
    }

    private static string Scratch() => Path.Combine("devtools", "_handover", ".work", $"{Guid.NewGuid():N}.db");

    /// <summary>The corpus, once the set is known to be asked in today's words over today's entries.</summary>
    private static HandoverWalkCorpus Open(string set)
    {
        var corpus = HandoverWalkCorpus.Build();
        var now = new Manifest(corpus.Digest, HandoverWalk.Protocol);
        var file = Path.Combine(set, "walk.json");
        if (!File.Exists(file))
        {
            Directory.CreateDirectory(Path.Combine(set, "walks"));
            Directory.CreateDirectory(Path.Combine(set, "dreams"));
            Store(file, now);
        }
        else if (Load<Manifest>(file) is var then && then != now)
            throw new InvalidDataException($"{set} holds walks of {then}; this build asks {now}. Name another folder with --set.");
        return corpus;
    }

    private static async Task ReadAsync(string set, string reader, ReaderCard card, Action<LyntaiBuilder> add, string? only)
    {
        var corpus = Open(set);
        var folder = Path.Combine(set, "walks", reader);
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "reader.json");
        if (!File.Exists(file)) Store(file, card);
        else if (Load<ReaderCard>(file) != card) throw new InvalidOperationException($"{file} names another reader.");
        await using var host = Host(add);
        var client = Newcomer(host);
        var dreams = Dreams(set, corpus.Digest).Select(d => $"dream-{d.Generation}").ToList();
        string[] arms = [.. HandoverWalk.Arms, .. dreams];
        if (only is not null && !arms.Contains(only)) throw new ArgumentException($"--arm is one of {string.Join(", ", arms)}.");
        using var originals = await HandoverWalkMemory.WriteAsync(Scratch(), corpus);
        foreach (var arm in arms.Where(a => only is null || a == only))
        {
            Directory.CreateDirectory(Path.Combine(folder, arm));
            var generation = dreams.IndexOf(arm) + 1;
            using var dreamt = generation == 0 ? null
                : await HandoverWalkMemory.OpenDreamtAsync(DreamFile(set, generation, ".db"), corpus, Load<Dream>(DreamFile(set, generation, ".json")).Book);
            foreach (var question in corpus.Questions)
            {
                var answer = Path.Combine(folder, arm, question.Ask.Id + ".json");
                if (File.Exists(answer)) continue;
                var walk = await HandoverWalk.RunAsync(client, dreamt ?? originals, corpus, question, arm);
                Store(answer, walk);
                if (!card.StandIn) Console.WriteLine($"  {arm} {question.Ask.Id}: {string.Join(", ", walk.Steps.Select(s => s.Tool))} in {walk.Milliseconds / 1000:F1} s");
            }
        }
    }

    // ---- the grades

    internal static async Task<List<Graded>> GradeAsync(string set, string[] args, string? tokenizer, bool show, Func<string, int>? count = null)
    {
        var corpus = Open(set);
        var dreams = Dreams(set, corpus.Digest);
        count ??= Counter(tokenizer);
        string[] arms = [.. HandoverWalk.Arms, .. dreams.Select(d => $"dream-{d.Generation}")];
        Console.WriteLine($"{set}: corpus {corpus.Digest}, protocol {HandoverWalk.Protocol}, {corpus.Answerable} questions with an answer, {corpus.Questions.Count - corpus.Answerable} without");
        foreach (var d in dreams)
            Console.WriteLine($"  dream-{d.Generation} by {d.Provider}/{d.Model ?? "-"}{(d.StandIn ? " STAND-IN" : "")}: {d.Calls} calls, tokens {Figure(d.InputTokens)} in {Figure(d.OutputTokens)} out, " +
                $"{Usd(d.CostUsd)}, {d.Milliseconds / 1000:F1} s");
        var graded = new List<Graded>();
        foreach (var folder in Directory.GetDirectories(Path.Combine(set, "walks")).Order(StringComparer.Ordinal))
        {
            var card = Load<ReaderCard>(Path.Combine(folder, "reader.json"));
            var walks = new List<(HandoverWalkQuestion Question, HandoverWalkRecord Walk, HandoverWalkGrade Grade)>();
            foreach (var arm in arms)
            foreach (var question in corpus.Questions)
            {
                var file = Path.Combine(folder, arm, question.Ask.Id + ".json");
                if (!File.Exists(file)) continue;
                var walk = Load<HandoverWalkRecord>(file);
                if (walk.Protocol != HandoverWalk.Protocol) throw new InvalidDataException($"{file} answers other instructions.");
                var grade = HandoverWalkGrading.Grade(question, walk);
                walks.Add((question, walk, grade));
                if (show && grade.Grade.Outcome is not (HandoverOutcome.Right or HandoverOutcome.Unknown))
                    Console.WriteLine($"  {Path.GetFileName(folder)} {arm} {question.Ask.Id} {grade.Grade.Outcome} {grade.Grade.Mistake}: said {JsonSerializer.Serialize(walk.Reply, Plain)}, " +
                        $"gold '{string.Join(", ", question.Ask.Gold)}'{(grade.Reached ? "" : ", which was never shown whole")}");
            }
            var reader = new HandoverReader(Path.GetFileName(folder), card.Vendor, card.Model, card.StandIn,
                [.. walks.Select(w => new HandoverRow(w.Walk.Arm, w.Question.Matter, w.Question.Ask, w.Grade.Grade))]);
            graded.Add(new(reader, walks));
            Print(graded[^1], card, corpus, [.. arms.Where(a => walks.Any(w => w.Walk.Arm == a))], count, tokenizer, [.. dreams.Where(d => !d.StandIn).Select(d => $"dream-{d.Generation}")]);
        }

        var (recommended, why) = HandoverWalkBar.Recommend([.. graded.Select(g => g.Reader)], corpus.Answerable);
        Console.WriteLine($"\nReads to give a newcomer, fewest first {string.Join(" < ", HandoverWalk.Arms)}: {recommended ?? "NO VERDICT"} ({why})");
        if (graded.Count == 0) Console.WriteLine("No reader has walked yet.");
        if (args.Length > 0 && graded.Any(g => !g.Reader.StandIn))
        {
            var results = new BenchResults("handover-walk", "answer-right-and-shown", args);
            foreach (var row in graded.Where(g => !g.Reader.StandIn).SelectMany(g => g.Reader.Rows.Where(r => r.Question.Answerable).Select(r => (g.Reader.Name, Row: r))))
                results.Add($"{row.Name}/{row.Row.Arm}", row.Row.Question.Id, row.Row.Right);
            await results.WriteAsync();
        }
        return graded;
    }

    private static void Print(Graded graded, ReaderCard card, HandoverWalkCorpus corpus, string[] arms, Func<string, int>? count, string? tokenizer, List<string> dreams)
    {
        var (reader, walks) = graded;
        var whole = HandoverTokens.WholeInput(card.Provider);
        Console.WriteLine($"\n{reader.Name} ({reader.Vendor}, {reader.Model}){(reader.StandIn ? "  STAND-IN: checks the pipeline, is no result" : "")}");
        Console.WriteLine($"  {"arm",-9}{"right",7}{"unshown",9}{"wrong",7}{"unknown",9}{"unread.",9} | {"no answer: said so",18}{"made up",9} | {"had it all",11}{"answered",10} | {"lookup",7}{"wander",7}{"retrace",8}");
        foreach (var arm in arms)
        {
            var of = walks.Where(w => w.Walk.Arm == arm).ToList();
            var asked = of.Where(w => w.Question.Ask.Answerable).ToList();
            var none = of.Where(w => !w.Question.Ask.Answerable).ToList();
            int Count(HandoverOutcome o) => asked.Count(w => w.Grade.Grade.Outcome == o);
            int Read(string tool) => of.Sum(w => w.Walk.Steps.Count(s => s.Tool == tool));
            // had it all, and what it then made of it: a walk that missed the entry and a reader that misread it are two faults
            Console.WriteLine($"  {arm,-9}{$"{Count(HandoverOutcome.Right)}/{asked.Count}",7}{Count(HandoverOutcome.Unsupported),9}{Count(HandoverOutcome.Wrong),7}{Count(HandoverOutcome.Unknown),9}" +
                $"{Count(HandoverOutcome.Invalid),9} | {none.Count(w => w.Grade.Grade.Outcome == HandoverOutcome.Unknown) + "/" + none.Count,18}{none.Count(w => w.Grade.Grade.Outcome == HandoverOutcome.Wrong),9} | " +
                $"{$"{asked.Count(w => w.Grade.Reached)}/{asked.Count}",11}{asked.Count(w => w.Grade.Reached && w.Grade.Grade.Outcome == HandoverOutcome.Right),10} | {Read("lookup"),7}{Read("wander"),7}{Read("retrace"),8}");
        }
        Console.WriteLine($"  {"arm",-9}{"calls",7}{"tokens in",11}{"out",8}{"cost",10}{"seconds",9} | memory tokens as its maker reported, and as {(count is null ? "a tokenizer counts (name one with --tokenizer)" : $"{Named(tokenizer)} counts")}");
        foreach (var arm in arms)
        {
            var of = walks.Where(w => w.Walk.Arm == arm).Select(w => w.Walk).ToList();
            var calls = of.SelectMany(w => w.Calls).ToList();
            var reported = of.Select(w => HandoverTokens.Reported(w, whole)).ToList();
            Console.WriteLine($"  {arm,-9}{calls.Count,7}{(whole ? Told(calls.Select(c => c.Input)) : "unknown"),11}{Told(calls.Select(c => c.Output)),8}" +
                $"{Usd(calls.All(c => c.CostUsd is not null) ? calls.Sum(c => c.CostUsd) : null),10}{(of.Sum(w => w.Milliseconds) / 1000).ToString("F1", CultureInfo.InvariantCulture),9} | " +
                $"{Told(reported)}, {Figure(count is null ? null : of.Sum(w => HandoverTokens.Counted(w, count)))}");
        }
        foreach (var arm in arms)
        {
            var asked = walks.Where(w => w.Walk.Arm == arm && w.Question.Ask.Answerable).ToList();
            var mistakes = string.Join(" ", asked.Where(w => w.Grade.Grade.Outcome is HandoverOutcome.Wrong or HandoverOutcome.Unsupported)
                .CountBy(w => $"{(w.Grade.Grade.Outcome == HandoverOutcome.Wrong ? "wrong" : "unshown")}:{w.Grade.Grade.Mistake}").OrderByDescending(m => m.Value).Select(m => $"{m.Key}={m.Value}"));
            Console.WriteLine($"  {arm,-9}{ByKind(asked, w => w.Grade.Grade.Outcome == HandoverOutcome.Right)}  | {(mistakes.Length == 0 ? "-" : mistakes)}" +
                (asked.Count(w => w.Grade.Refined) is > 0 and var refined ? $"  | {refined} rest on a refinement" : ""));
        }
        for (var i = 0; i < arms.Length; i++)
        for (var j = i + 1; j < arms.Length; j++)
        {
            var c = HandoverBar.Compare(reader, arms[j], arms[i]);
            Console.WriteLine($"  {c.Arm} against {c.Than}: +{c.Gained} -{c.Lost} of {c.Questions}, {BenchStats.Format(c.P)}, {c.WrongMore} more wrong, worse in {c.HistoriesDown} matters: " +
                (reader.StandIn ? "not judged, a stand-in" : c.Clears ? "clears" : "does not clear"));
        }
        if (HandoverBar.Unfit(reader, HandoverWalk.Arms, corpus.Answerable) is { } unfit) Console.WriteLine($"  carries no verdict: {unfit}");
        if (!arms.Contains(HandoverWalk.Free)) return;

        List<string> read = [.. dreams.Where(d => walks.Count(w => w.Walk.Arm == d) == corpus.Questions.Count)];
        List<HandoverWalkRecord> compared = [.. walks.Where(w => w.Walk.Arm == HandoverWalk.Free || read.Contains(w.Walk.Arm)).Select(w => w.Walk)];
        var (tokens, by) = HandoverTokens.Choose(compared, whole, count, Named(tokenizer));
        var matters = walks.ToDictionary(w => (w.Walk.Arm, w.Walk.Question), w => w.Question.Matter);
        var dream = HandoverWalkBar.Dream(reader, read, tokens is null ? null : (arm, matter) =>
            compared.Where(w => w.Arm == arm && matters[(w.Arm, w.Question)] == matter).Sum(tokens), corpus.Questions.Select(q => q.Matter).Distinct().Count());
        Console.WriteLine($"  dreaming, by D398's rule per memory token {by}: {(dream.Meets ? "MET" : "not met, lacks " + string.Join("; ", dream.Missing))}" +
            (dream.Ratio == 0 ? "" : $" ({dream.Ratio:+0.0%;-0.0%}, interval {dream.Low:+0.00;-0.00} to {dream.High:+0.00;-0.00} right per 1,000)"));
    }

    private static string ByKind(IEnumerable<(HandoverWalkQuestion Question, HandoverWalkRecord Walk, HandoverWalkGrade Grade)> walks,
        Func<(HandoverWalkQuestion Question, HandoverWalkRecord Walk, HandoverWalkGrade Grade), bool> holds) =>
        string.Join("  ", walks.GroupBy(w => w.Question.Ask.Kind).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Count(holds)}/{g.Count()}"));

    /// <summary>A model folder's own tokenizer. Every walk tells many of the same words, so each text is counted once.</summary>
    private static Func<string, int>? Counter(string? folder)
    {
        if (folder is null) return null;
        var count = SweepDoubles.InProcessVectorProvider.Tokenizer(folder);
        var known = new Dictionary<string, int>();
        return text => known.TryGetValue(text, out var n) ? n : known[text] = count(text);
    }

    private static string? Named(string? tokenizer) => tokenizer is null ? null : Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(tokenizer)));
    private static string Figure(long? figure) => figure?.ToString(CultureInfo.InvariantCulture) ?? "unknown";
    private static string Usd(double? cost) => cost is { } c ? "$" + c.ToString("F3", CultureInfo.InvariantCulture) : "unknown";

    // ---- the pipeline, with nobody real in it

    /// <summary>The walk's half of <c>--handover smoke</c> by itself.</summary>
    private static async Task<int> SmokeAsync()
    {
        var failures = new List<string>();
        await SmokeAsync((holds, what) => { if (!holds) failures.Add(what); });
        foreach (var failure in failures) Console.WriteLine($"FAILED: {failure}");
        Console.WriteLine(failures.Count == 0 ? "\nwalk-smoke: the walk holds, from memory to verdict. STAND-INS ONLY, no result." : $"\nwalk-smoke: {failures.Count} failed");
        return failures.Count == 0 ? 0 : 1;
    }

    internal static async Task SmokeAsync(Action<bool, string> check)
    {
        var corpus = HandoverWalkCorpus.Build();
        // apart and side by side: each part writes a memory of its own
        var found = new List<(bool Holds, string What)>();
        var reads = Task.Run(() => HandoverWalkChecks.ReadsAsync(corpus, Scratch, (holds, what) => found.Add((holds, what))));

        var set = Path.Combine("devtools", "_handover", $".smoke-{Guid.NewGuid():N}");
        try
        {
            await DreamAsync(set, StandIn, null);
            await Task.WhenAll(HandoverWalkStandIns.Readers.Select(r => Task.Run(() => ReadAsync(set, r.Name, new(r.Vendor, "scripted", StandIn, StandIn: true),
                b => HandoverWalkStandIns.Add(b, HandoverWalkStandIns.Steer, (q, told) => r.Finish(corpus, q, told)), null))));
            var graded = await GradeAsync(set, [], "letters", show: false, count: text => text.Length);
            HandoverWalkChecks.Pipeline(corpus, graded, check);
            await reads;
            foreach (var (holds, what) in found) check(holds, what);
        }
        finally { if (Directory.Exists(set)) Directory.Delete(set, recursive: true); }
    }
}
