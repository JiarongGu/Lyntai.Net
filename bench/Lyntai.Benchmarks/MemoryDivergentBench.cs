using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Lyntai.Memory;
using Lyntai.Memory.Engines;
using Lyntai.Memory.Linking;
using Lyntai.Memory.Seeding;
using Lyntai.Memory.Traversal;
using Lyntai.Storage.Sqlite;
using Lyntai.Tests.Fakes;
using Lyntai.Tests.Memory.Corpus;
using Microsoft.Extensions.Logging;

namespace Lyntai.Benchmarks;

/// <summary>The instrument for the divergent read (<c>TASKS.md</c> D4): what a walk through <see cref="MemoryLenses.Wander"/>
/// reaches beyond its first page, each default-off option against the same read without it.
///
/// <para><b>Every arm differs from the arm it names by ONE thing.</b> The hub limit cuts <c>resembles</c> edges, which
/// <c>wander</c> does not walk, so it is paired with a read that walks every kind; under <c>wander</c> it would measure
/// nothing and look like a null. Walked-edge strengthening needs a history, so both of its arms are walked once by a caller's
/// choice and then measured by the same read that learns nothing.</para>
///
/// <para><b>Every arm is seen acting or gets no verdict</b> (<see cref="DivergentClaims"/>): the links its store held, the kinds
/// its walks went by, the pages it changed. A read that fails open stops the run, since it would score as a shorter walk.</para>
///
/// <para>Modes: <c>--inspect</c> prints the plan and embeds nothing; <c>--smoke</c> runs a small made-up corpus on a word-hash
/// embedder, which shows the instrument works and is marked as no evidence; <c>--compare before.json after.json</c> pairs two
/// saved runs; <c>--pool a.json,b.json</c> reads slices of one plan as one run. The full run needs a corpus and a local embedder,
/// served over HTTP or read from disk (<see cref="SweepDoubles.OnnxDirectoryVariable"/>), and refuses without either. The corpus is
/// a record set (<c>--dir</c>; this repository's own <c>docs</c> is one) or one LoCoMo conversation (<c>--conversation 1</c> to
/// <c>10</c>).</para></summary>
internal static class MemoryDivergentBench
{
    private const string Task = "divergent", Scope = "records", Cites = "cites";
    private const string EveryKind = "every-kind", Choosing = "choosing", Strengthening = "strengthening";
    private const int Page = 5, MaxItems = 25, Seeds = 3, Steps = 5, HubNeighbours = 10;

    /// <summary>Stores, and arms of one store, run at a time.</summary>
    private const int AtOnce = 4;

    /// <summary>How hard each hub option is set, <c>--hub-correction</c>, <c>--mutual-nearest</c> and <c>--max-incoming</c>. A
    /// value that refuses nothing over a corpus measures nothing there, and the report says so. The two limits default to the
    /// width of a write's similarity probe: at twice that, one refused none of 542 links and the other four.</summary>
    private sealed record Hubs(int Correction, int Mutual, int Incoming)
    {
        internal static Hubs Of(string[] args) =>
            new(Number(args, "--hub-correction", 10), Number(args, "--mutual-nearest", 5), Number(args, "--max-incoming", 5));
    }

    private static string Settings(string questions, Hubs hubs) =>
        $"page={Page} max={MaxItems} seeds={Seeds} steps={Steps} hops=1 hubs={HubNeighbours} questions={questions} "
        + $"hub-correction={hubs.Correction} mutual-nearest={hubs.Mutual} max-incoming={hubs.Incoming}";

    /// <param name="Off">The arm this is compared with.</param>
    /// <param name="Limit">The hub limit its store is written under; arms with the same one share a store.</param>
    /// <param name="Teach">A lens the questions are walked through once, by choice, before anything is measured.</param>
    private sealed record Arm(string Name, string? Off, string Lens = MemoryLenses.Wander, HubLimit? Limit = null,
        int? HubCorrection = null, IReadOnlyDictionary<string, double>? Shares = null, string? Teach = null)
    {
        /// <summary>Why the arm was not seen doing what its name says, or null when it was.</summary>
        public string? Unmet(DivergentArm? off, DivergentArm on) =>
            DivergentClaims.LeftAlone(on)
            ?? (Lens == EveryKind ? DivergentClaims.WalksResemblance(on) : DivergentClaims.Wanders(on))
            ?? (Teach is null ? null : DivergentClaims.Taught(on))
            ?? (off is null ? null
                : HubCorrection is not null ? DivergentClaims.MovesFirstPages(off, on)
                : Shares is { } shares ? DivergentClaims.Caps(off, on, shares.ToDictionary(s => s.Key, s => (int)Math.Floor(s.Value * MaxItems)))
                : Limit is not null ? DivergentClaims.LinksLess(off, on)
                : Teach is Strengthening ? DivergentClaims.Strengthens(off, on)
                : null);
    }

    private static IReadOnlyList<Arm> Arms(Hubs hubs) =>
    [
        new("wander", null),
        new("wander+hub-correction", "wander", HubCorrection: hubs.Correction),
        new("wander+kind-shares", "wander", Shares: MemoryEdgeKinds.Adjacency.ToDictionary(k => k, _ => 0.25)),
        new("every-kind", "wander", EveryKind),
        new("every-kind+mutual", "every-kind", EveryKind, HubLimit.MutualNearest(hubs.Mutual)),
        new("every-kind+max-incoming", "every-kind", EveryKind, HubLimit.MaxIncoming(hubs.Incoming)),
        new("wander+history", null, Teach: Choosing),
        new("wander+history+strengthened", "wander+history", Teach: Strengthening),
    ];

    internal static async Task<int> RunAsync(string[] args)
    {
        if (Array.IndexOf(args, "--compare") is >= 0 and var at) return await CompareAsync(args, at);
        if (args.Contains("--pool")) return await PoolAsync(Value(args, "--pool"));
        try { return await MeasureAsync(args); }
        catch (InvalidOperationException ex) { return Refuse(ex.Message); }
    }

    private static async Task<int> MeasureAsync(string[] args)
    {
        if (args.Contains(BenchResults.OptionFlag))
            return Refuse($"every option is already an arm here, off and on in one run; {BenchResults.OptionFlag} is memory-locomo's.");
        var smoke = args.Contains("--smoke");
        var locomo = args.Contains("--conversation");
        if (locomo && (smoke || new[] { "--dir", "--chunks", "--skip", "--per-kind" }.Any(args.Contains)))
            return Refuse("--conversation is one whole LoCoMo conversation and every question it answers; it takes no --smoke, --dir, --chunks, --skip or --per-kind.");
        // 20 a kind is 40 made-up questions, enough to pass MinPairs; a verdict on the first page takes about a hundred
        var perKind = Number(args, "--per-kind", smoke ? 20 : 80);
        var hubs = Hubs.Of(args);
        var settings = locomo ? Settings("all", hubs) : Settings($"{perKind}/kind", hubs);
        IReadOnlyList<CorpusRecord> records = [];
        if (locomo) { }
        else if (smoke) records = MadeUp(160);
        else
        {
            var dir = Value(args, "--dir") ?? Environment.GetEnvironmentVariable("LYNTAI_CORPUS_DIR")
                ?? Path.Combine("devtools", "_corpus");
            if (!Directory.Exists(dir)) return Refuse($"no corpus directory at '{dir}'; point --dir at one, or try --smoke.");
            records = MemoryCorpusBench.Load(dir);
        }

        if ((locomo ? Conversation(args) : Records(records, args, perKind)) is not { } material) return 1;
        var (entries, links, questions, holds) = material;
        var chosen = Value(args, "--arms")?.Split(',').ToHashSet(StringComparer.Ordinal);
        if (chosen?.FirstOrDefault(n => Arms(hubs).All(a => a.Name != n)) is { } unknown) return Refuse($"no arm is called '{unknown}'.");
        var arms = Arms(hubs).Where(a => chosen?.Contains(a.Name) != false).ToList();

        Console.WriteLine($"memory-divergent: {holds}\n  {settings}");
        foreach (var arm in arms) Console.WriteLine($"  {arm.Name,-30} {(arm.Off is null ? "baseline" : $"against {arm.Off}")}");
        foreach (var arm in arms.Where(a => a.Off is not null && arms.All(b => b.Name != a.Off)))
            Console.WriteLine($"  ! {arm.Name} has nothing to compare with: {arm.Off} was not selected");
        if (args.Contains("--inspect")) return 0;
        if (entries.Count == 0 || questions.Count == 0) return Refuse("the corpus yields no entries or no questions.");

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        var embedder = smoke ? new SweepDoubles.CachingVectorProvider(new FakeVectorProvider(256))
            : await SweepDoubles.TryRealVectorProviderAsync(http, "memory-divergent");
        if (embedder is null) return Refuse("a walk by meaning needs a real embedder; --smoke exercises the instrument without one.");

        var embedding = Stopwatch.StartNew();
        await embedder.WarmAsync(entries.Select(e => e.Text).Concat(questions.Select(q => q.Text)), AtOnce);
        var vectors = new List<float[]>();
        foreach (var entry in entries) vectors.Add((await embedder.EmbedAsync([entry.Text]))[0]);
        var space = new DivergentSpace(vectors, [.. entries.Select(e => e.Ground)], HubNeighbours);
        Console.WriteLine($"  {space.Hubs} hub(s) among {space.Count} entries; embedded in {embedding.Elapsed.TotalSeconds:F1}s");

        var measured = new ConcurrentDictionary<string, DivergentArm>(StringComparer.Ordinal);
        // a rehearsal's files never carry the name a measurement's do
        var name = smoke ? "divergent-smoke" : "divergent";
        var rows = new BenchResults(name, "first-page-hit", args);
        // stores share nothing and each arm walks its own copy, so running them side by side changes the time and no number
        await Parallel.ForEachAsync(arms.GroupBy(a => a.Limit), new ParallelOptions { MaxDegreeOfParallelism = AtOnce }, async (store, _) =>
        {
            using var db = new MemoryPolicySweep.SweepDb(durable: false);
            var index = new InMemoryVectorStore();
            var clock = Stopwatch.StartNew();
            var faults = new Faults();
            var positions = await IngestAsync(Engine(db, index, embedder, store.Key, null, faults), entries, links);
            faults.ThrowIfAny("the writes");
            var written = State(db);
            Console.WriteLine($"  store of {string.Join(", ", store.Select(a => a.Name))}: written in {clock.Elapsed.TotalSeconds:F1}s");

            // a clone each: teaching writes to the store, and a sibling must not read what it wrote
            var copies = store.Select(arm => (Arm: arm, Db: db.Clone())).ToList();
            await Parallel.ForEachAsync(copies, new ParallelOptions { MaxDegreeOfParallelism = AtOnce }, async (copy, _) =>
            {
                using var own = copy.Db;
                measured[copy.Arm.Name] = await MeasureArmAsync(copy.Arm, own, index, written);
            });

            async Task<DivergentArm> MeasureArmAsync(Arm arm, MemoryPolicySweep.SweepDb copy, InMemoryVectorStore index, Stored written)
            {
                var clock = Stopwatch.StartNew();
                var faults = new Faults();
                var engine = new Watched(Engine(copy, index, embedder, arm.Limit, arm.HubCorrection, faults), faults);
                if (arm.Teach is { } lens)
                    foreach (var q in questions) await WalkAsync(engine, q, arm with { Lens = lens }, positions);
                var before = State(copy);

                var readings = new List<DivergentReading>();
                foreach (var q in questions)
                {
                    readings.Add(space.Measure(await WalkAsync(engine, q, arm, positions), (await embedder.EmbedAsync([q.Text]))[0], q.Gold, MaxItems));
                }

                faults.ThrowIfAny(arm.Name);
                var (edges, weights) = Tally(copy);
                Console.WriteLine($"  {arm.Name}: walked in {clock.Elapsed.TotalSeconds:F1}s");
                return new DivergentArm(arm.Name, arm.Off, readings)
                {
                    Store = new DivergentStore(edges, weights, before.Entries.Except(written.Entries).Count(), before.Equals(State(copy))),
                };
            }
        });

        foreach (var arm in arms)
            foreach (var reading in measured[arm.Name].Readings) rows.Add(arm.Name, reading.Question, reading.FirstPageHit,
                page: reading.Path![0].Select(i => i.ToString(CultureInfo.InvariantCulture)));
        var seen = arms.Select(a => measured[a.Name] with { Unmet = a.Unmet(a.Off is null ? null : measured.GetValueOrDefault(a.Off), measured[a.Name]) }).ToList();
        var run = new DivergentRun(smoke ? "word-hash stand-in" : $"{SweepDoubles.ServedOrRequestedModel} ({SweepDoubles.Endpoint})",
            // the links are part of what was walked, so runs over other links do not pair
            BenchResults.Fingerprint([.. entries.Select(e => e.Text), .. links.Select(l => $"{l.From}>{l.To}")]), settings,
            BenchResults.GitCommit(), !smoke, seen)
        {
            Holds = $"{holds}; {SweepDoubles.TruncatedInputs} input(s) cut by the embedder", Command = Command(args),
        };
        await rows.WriteAsync();
        await SaveAsync(name, DivergentReport.Render("The divergent read, each option off and on", run, DivergentComparison.Within(run)), run,
            Number(args, "--read", 0) is > 0 and var read
                ? DivergentSheet.Render(run, questions.ToDictionary(q => q.Key, q => q.Text), [.. entries.Select(e => e.Text)], read) : null);
        return 0;
    }

    /// <summary>The run as a line to type again. A corpus outside this repository is named by its last directory alone, since a
    /// report may be pasted somewhere.</summary>
    private static string Command(string[] args)
    {
        var shown = args.Where(a => a != "--divergent").ToList();
        if (shown.IndexOf("--dir") is >= 0 and var at && at + 1 < shown.Count && Path.IsPathRooted(shown[at + 1]))
            shown[at + 1] = $"<{Path.GetFileName(Path.TrimEndingDirectorySeparator(shown[at + 1]))}>";
        return $"node devtools/dev.mjs memory-divergent {string.Join(' ', shown)}".TrimEnd();
    }

    /// <param name="Ground">What the entry is part of: its record, or its session in a conversation. New ground is counted in it.</param>
    private sealed record Entry(string Text, string Ground);

    /// <param name="Key">Stable across runs, so two runs pair on it.</param>
    /// <param name="Gold">The entries that answer it, by position.</param>
    private sealed record Asked(string Key, string Text, IReadOnlySet<int> Gold);

    private sealed record Material(IReadOnlyList<Entry> Entries, IReadOnlyList<(string From, string To)> Links, IReadOnlyList<Asked> Questions,
        string Holds);

    private static Material Records(IReadOnlyList<CorpusRecord> records, string[] args, int perKind)
    {
        // one entry per text: the engine stores a repeated text once, so a second copy would be an entry no walk can reach
        // --skip takes a later stretch of the same records, so a reading can be tried on entries it was not made on
        var chunks = RecordChunker.Chunk(records).DistinctBy(c => c.Text).Skip(Number(args, "--skip", 0)).Take(Number(args, "--chunks", 1500)).ToList();
        var present = chunks.Select(c => c.RecordKey).ToHashSet(StringComparer.Ordinal);
        var links = Links(records, present);
        static string Key(CorpusQuestion q) => $"{q.Kind}:{MemoryContentKey.Of(q.Text)}";
        var questions = QuestionBuilder.Build([.. records.Where(r => present.Contains(r.Key))], perKind, seed: 1).DistinctBy(Key).ToList();
        return new Material([.. chunks.Select(c => new Entry(c.Text, c.RecordKey))], links,
            [.. questions.Select(q => new Asked(Key(q), q.Text, Enumerable.Range(0, chunks.Count)
                .Where(i => q.Gold.Any(g => g.Role == q.Primary && g.Matches(chunks[i]))).ToHashSet()))],
            $"{chunks.Count} entries of {present.Count} records, out of "
            + $"{string.Join(", ", records.GroupBy(r => r.Kind).OrderBy(g => g.Key).Select(g => $"{g.Count()} {g.Key}"))} read; {links.Count} cited pairs; "
            + $"questions {string.Join(", ", questions.GroupBy(q => q.Kind).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Count()}"))}");
    }

    /// <summary>One LoCoMo conversation: a turn is an entry, its session the ground, and a question's evidence turns its answer. No
    /// app link is made up for it, so a walk has only the edges the engine writes itself.</summary>
    private static Material? Conversation(string[] args)
    {
        var path = Environment.GetEnvironmentVariable(MemoryLocomoBench.DataVariable) ?? Path.Combine("devtools", "_bench-data", "locomo10.json");
        if (!File.Exists(path))
        {
            Refuse($"no LoCoMo file at '{path}'; memory-locomo prints how to fetch it, and {MemoryLocomoBench.DataVariable} names another place.");
            return null;
        }

        var (conversations, all) = MemoryLocomoBench.Load(path);
        if (Number(args, "--conversation", 0) is var n && (n < 1 || n > conversations.Count))
        {
            Refuse($"--conversation takes one of LoCoMo's, 1 to {conversations.Count}.");
            return null;
        }

        var (id, said) = conversations[n - 1];
        var turns = said.DistinctBy(t => t.Written).ToList();
        var asked = all.Where(q => q.ConvId == id)
            .Select(q => new Asked(q.Id, q.Text, Enumerable.Range(0, turns.Count).Where(i => q.Evidence.Contains(turns[i].DiaId)).ToHashSet()))
            .Where(q => q.Gold.Count > 0).ToList();
        // "D3:12" is turn 12 of session 3
        var entries = turns.Select(t => new Entry(t.Written, $"{id}/{t.DiaId.Split(':')[0]}")).ToList();
        return new Material(entries, [], asked,
            $"LoCoMo {id}: {entries.Count} turns of {entries.DistinctBy(e => e.Ground).Count()} sessions, no app links; {asked.Count} questions whose evidence is held");
    }

    /// <summary>Reads slices of one plan as one run. Its interval treats every question alike, so the slices are printed one by one
    /// too: a pooled move most slices do not share is a few slices' move.</summary>
    private static async Task<int> PoolAsync(string? files)
    {
        try
        {
            var runs = new List<DivergentRun>();
            foreach (var file in (files ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
                runs.Add(JsonSerializer.Deserialize<DivergentRun>(await File.ReadAllTextAsync(file)) ?? throw new InvalidOperationException($"{file} holds no run."));
            if (runs.Count < 2) return Refuse("--pool takes two or more saved runs: --pool a.json,b.json");
            var pooled = DivergentComparison.Pool(runs);
            await SaveAsync("divergent-pool", DivergentReport.Render($"The divergent read over {runs.Count} slices", pooled, DivergentComparison.Within(pooled))
                + DivergentReport.Slices(runs), pooled);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException)
        {
            return Refuse(ex.Message);
        }
    }

    private static async Task<int> CompareAsync(string[] args, int at)
    {
        if (at + 2 >= args.Length) return Refuse("--compare takes two saved runs: --compare before.json after.json");
        try
        {
            var before = JsonSerializer.Deserialize<DivergentRun>(await File.ReadAllTextAsync(args[at + 1]));
            var after = JsonSerializer.Deserialize<DivergentRun>(await File.ReadAllTextAsync(args[at + 2]));
            if (before?.Arms is null || after?.Arms is null) return Refuse("a file holds no run.");
            await SaveAsync("divergent-compare", DivergentReport.Render(
                $"The divergent read at {before.Commit ?? "?"} and at {after.Commit ?? "?"}", after, DivergentComparison.Between(before, after)));
            return 0;
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException)
        {
            return Refuse(ex.Message);
        }
    }

    private static GraphMemoryEngine Engine(MemoryPolicySweep.SweepDb db, InMemoryVectorStore index,
        SweepDoubles.CachingVectorProvider embedder, HubLimit? limit, int? correction, Faults faults)
    {
        static bool Direct(IMemorySeedSource s) => s.Kind is MemorySeedKind.Lexical or MemorySeedKind.Semantic;
        // wander's own traversal, restated because a lens cannot be built from a built-in one
        var wander = new KindWeightedTraversal(new Dictionary<string, double> { [MemoryEdgeKinds.Resembles] = 0 });
        MemoryLens Learns(bool strengthen) => new()
        {
            Seeds = Direct, Traversal = wander, RecallHops = 0,
            Learning = new MemoryLearning(MemoryReinforcementActs.Expansion) { StrengthenWalkedEdge = strengthen },
        };
        return new GraphMemoryEngine(Task, new SqliteMemoryGraphStore(db.Factory),
            // the measured read must leave the store as it found it, or question order becomes a factor
            options: new GraphMemoryOptions { ReinforceOn = MemoryReinforcementActs.None, CoRecallCap = 0, LogReviews = false },
            seams: new GraphMemorySeams
            {
                Providers = [embedder],
                Vectors = index,
                SeedSources = [new LexicalSeedSource(), new SubjectSeedSource(),
                    new SemanticSeedSource([embedder], index, new SemanticSeedOptions { HubCorrection = correction }, faults.Log<SemanticSeedSource>())],
                Linking = ReadOption.DefaultLinking(limit),
                Lenses = new Dictionary<string, MemoryLens>
                {
                    [EveryKind] = new()
                    {
                        Seeds = Direct, Traversal = new KindWeightedTraversal(), RecallHops = 0, Learning = MemoryLearning.None,
                    },
                    [Choosing] = Learns(false),
                    [Strengthening] = Learns(true),
                },
            },
            logger: faults.Log<GraphMemoryEngine>());
    }

    /// <summary>What a record names is the link an app would write: a reason to go somewhere that is not resemblance. Each pair
    /// once, whichever of the two names the other.</summary>
    private static List<(string From, string To)> Links(IReadOnlyList<CorpusRecord> records, HashSet<string> present)
    {
        var taken = new HashSet<(string, string)>();
        return [.. from record in records where present.Contains(record.Key)
                   from other in RecordParser.Names(record) where present.Contains(other)
                   where taken.Add(string.CompareOrdinal(record.Key, other) < 0 ? (record.Key, other) : (other, record.Key))
                   select (record.Key, other)];
    }

    private static async Task<Dictionary<string, int>> IngestAsync(GraphMemoryEngine engine, IReadOnlyList<Entry> entries,
        IReadOnlyList<(string From, string To)> links)
    {
        var at = new Dictionary<string, int>(StringComparer.Ordinal);
        var first = new Dictionary<string, MemoryRef>(StringComparer.Ordinal);
        var clock = new Stopwatch();
        for (var i = 0; i < entries.Count; i++)
        {
            clock.Restart();
            var reference = (await engine.RememberAsync(new MemoryWrite(Task, Scope, entries[i].Text))).Reference;
            if (clock.Elapsed > MemoryLocomoBench.StalledWrite)
                throw new InvalidOperationException($"write {i + 1} took {clock.Elapsed.TotalSeconds:F1}s, which the engine reads as the end of a "
                    + "burst: this store would age unlike its siblings. Run it again on a quieter machine.");
            at.TryAdd(reference.Id, i);
            if (!first.TryAdd(entries[i].Ground, reference)) continue;
            // written as soon as both ends are held: linked after the last write, every citation would be the youngest edge
            foreach (var (from, to) in links.Where(l => l.From == entries[i].Ground || l.To == entries[i].Ground))
                if (first.TryGetValue(from, out var a) && first.TryGetValue(to, out var b)) await engine.LinkAsync(a, b, Cites, symmetric: true);
        }

        return at;
    }

    /// <summary>Every value a read could change, so a store can be seen to have changed or not.</summary>
    private sealed record Stored(HashSet<string> Entries, HashSet<string> Edges)
    {
        public bool Equals(Stored? other) => other is not null && Entries.SetEquals(other.Entries) && Edges.SetEquals(other.Edges);

        public override int GetHashCode() => Entries.Count;
    }

    private static Stored State(MemoryPolicySweep.SweepDb db) => new(
        [.. Rows(db, "SELECT id, stability, difficulty, salience, recall_count, last_recalled_position, revision FROM lyntai_memory_node")],
        [.. Rows(db, "SELECT from_id, to_id, kind, weight, strengthened_position FROM lyntai_memory_edge")]);

    private static (Dictionary<string, int> Edges, Dictionary<string, double> Weights) Tally(MemoryPolicySweep.SweepDb db)
    {
        var kinds = Rows(db, "SELECT kind, COUNT(*), SUM(weight) FROM lyntai_memory_edge GROUP BY kind").Select(r => r.Split('|')).ToList();
        return (kinds.ToDictionary(k => k[0], k => int.Parse(k[1], CultureInfo.InvariantCulture)),
            kinds.ToDictionary(k => k[0], k => double.Parse(k[2], CultureInfo.InvariantCulture)));
    }

    private static List<string> Rows(MemoryPolicySweep.SweepDb db, string sql)
    {
        using var connection = db.Factory.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var rows = new List<string>();
        while (reader.Read())
            rows.Add(string.Join('|', Enumerable.Range(0, reader.FieldCount).Select(i => Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture))));
        return rows;
    }

    /// <summary>What the memory failed open on. A reader is right to carry on without it; a measurement of the read is not.</summary>
    private sealed class Faults
    {
        private readonly List<string> _seen = [];

        internal ILogger<T> Log<T>() => new Sink<T>(this);

        internal void Add(string what) => _seen.Add(what);

        internal void ThrowIfAny(string during)
        {
            if (_seen.Count > 0) throw new InvalidOperationException($"{during}: {_seen.Count} fault(s) were passed over, the first: {_seen[0]}");
        }

        private sealed class Sink<T>(Faults faults) : ILogger<T>
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel level) => level >= LogLevel.Warning;

            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> format)
            {
                if (IsEnabled(level)) faults.Add($"{format(state, exception)} {exception?.Message}".TrimEnd());
            }
        }
    }

    /// <summary>The engine as a walk meets it, noting the throws a walk ends quietly on.</summary>
    private sealed class Watched(GraphMemoryEngine engine, Faults faults) : IMemoryEngine, IExpandableMemory
    {
        public string Name => engine.Name;

        public MemoryGrades Supported => engine.Supported;

        public Task<MemoryWriteResult> RememberAsync(MemoryWrite write, CancellationToken ct = default) => engine.RememberAsync(write, ct);

        public Task<MemoryRecall> RecallAsync(MemoryQuery query, CancellationToken ct = default) => Noted(() => engine.RecallAsync(query, ct));

        public Task<MemoryRecall> ExpandAsync(MemoryExpansion expansion, CancellationToken ct = default) =>
            Noted(() => engine.ExpandAsync(expansion, ct));

        private async Task<MemoryRecall> Noted(Func<Task<MemoryRecall>> read)
        {
            try { return await read(); }
            catch (Exception ex)
            {
                faults.Add(ex.Message);
                throw;
            }
        }
    }

    private static async Task<DivergentWalk> WalkAsync(IMemoryEngine engine, Asked q, Arm arm, Dictionary<string, int> at)
    {
        var teaching = arm.Lens is Choosing or Strengthening;
        var options = new MemoryWalkOptions
        {
            Lens = arm.Lens, SeedsPerStep = Seeds, Hops = 1, MaxItems = MaxItems,
            // the default order, stated by a caller: only a caller's choice teaches
            SeedSelector = teaching ? s => s.NewItems.Take(Seeds) : null,
        };
        List<int> first = [];
        var steps = new List<IReadOnlyList<int>>();
        var along = new Dictionary<string, int>(StringComparer.Ordinal);
        var read = arm.Shares is { } shares ? new KindShares(engine, shares, MaxItems) : engine;
        await foreach (var step in read.WalkAsync(new MemoryQuery(Task, Scope, q.Text, Page), options))
        {
            List<int> held = [.. step.NewItems.Select(i => at[i.Reference.Id])];
            foreach (var reach in step.NewItems.Select(i => i.Reach).OfType<MemoryReach>())
                along[reach.Kind] = along.GetValueOrDefault(reach.Kind) + 1;
            if (step.Number > 1) steps.Add(held);
            else if (step.Ran == MemorySources.None) throw new InvalidOperationException($"{arm.Name}: a recall faulted, so its walk measures nothing.");
            else first = held;
            if (step.Number > Steps) break;
        }

        return new DivergentWalk(q.Key, first, steps) { Along = along };
    }

    /// <summary>A small corpus with the shapes a walk meets: topics, citations across them, and general entries near everything.</summary>
    private static List<CorpusRecord> MadeUp(int count)
    {
        string[] topics = ["harbour tide rope anchor", "oven flour yeast crust", "orbit probe thrust fuel", "violin bow string tuning",
            "glacier ice crevasse melt", "ledger audit invoice tax", "orchard graft apple frost", "circuit relay voltage fuse"];
        return [.. Enumerable.Range(0, count).Select(i =>
        {
            var words = i % 20 == 0 ? string.Join(' ', topics) : topics[i % topics.Length];
            return new CorpusRecord($"D{i}", RecordKind.Decision, $"Choice {i} about {words}", new DateOnly(2026, 1, 1).AddDays(i), [],
                i >= 7 && i % 3 == 0 ? [$"D{i - 7}"] : [],
                [
                    new RecordSection("decision", "Decision", "", $"Record {i} settles how {words} is handled, item {i * 7 % 13} first."),
                    new RecordSection("rejected", "Rejected", "", $"Leaving {words} to chance in case {i}, which cost {i * 5 % 11} days."),
                ]);
        })];
    }

    private static async Task SaveAsync(string name, string report, DivergentRun? run = null, string? sheet = null)
    {
        var dir = Path.Combine("devtools", "_bench-results");
        Directory.CreateDirectory(dir);
        // the report claims the name, so slices run side by side that end in one second keep a file each
        var stem = Path.ChangeExtension(await BenchResults.WriteNewAsync(Path.Combine(dir, $"{name}-{DateTime.Now:yyyyMMdd-HHmmss}"), [report], ".md"), null);
        if (run is not null) await File.WriteAllTextAsync($"{stem}.json", JsonSerializer.Serialize(run));
        // the corpus's own text, so it goes to its file and never to the console
        if (sheet is not null) await File.WriteAllTextAsync($"{stem}-read.md", sheet);
        Console.WriteLine($"\n{report}\n  saved: {stem}.md{(run is null ? "" : " and .json, which --compare reads")}{(sheet is null ? "" : $"\n  to read: {stem}-read.md")}");
    }

    private static int Number(string[] args, string name, int otherwise) => Value(args, name) is { } v ? int.Parse(v) : otherwise;

    private static string? Value(string[] args, string name) =>
        Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;

    private static int Refuse(string why)
    {
        Console.Error.WriteLine($"memory-divergent: {why}");
        return 1;
    }
}
