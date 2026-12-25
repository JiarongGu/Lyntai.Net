using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Lyntai.Inference;
using Lyntai.Memory;
using Lyntai.Providers.ClaudeCli;
using Microsoft.Extensions.DependencyInjection;

namespace Lyntai.Benchmarks;

/// <summary><c>--handover &lt;check|prepare|dream|answer|grade|smoke&gt;</c>: one agent works through a history and stops, and another
/// answers questions from what it is handed. <c>walk-*</c> is <see cref="MemoryHandoverWalkBench"/>'s, where it reads for itself. See this folder's README.md for the arms, the bar and what a number here means.</summary>
internal static class MemoryHandoverBench
{
    private const string DefaultSet = "devtools/_whole49/handoff/set-1";
    internal const string StandIn = "stand-in";
    internal static readonly string[] Arms = ["none", "brief", "memory", "both"];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>One message to send. <paramref name="Evidence"/> says, by question, whether it settles it, and names no answer.</summary>
    private sealed record Packet(string Id, string History, string Arm, string File, string Sha256, int Characters, int BriefCharacters,
        int MemoryCharacters, int MemoryEntries, IReadOnlyDictionary<string, string> Evidence);

    private sealed record Manifest(string Corpus, string Writer, int Page, int WalkSteps, int BriefBound, IReadOnlyList<Packet> Packets);

    private sealed record Cost(string History, int Entries, int EntryCharacters, double WriteMilliseconds, int WriteModelCalls, int Lookups,
        int Steps, double ReadMilliseconds, double BriefMilliseconds, bool BriefWithinBound, int BriefMessagesLeftOut, int BriefStepsLeftOut);

    private sealed record DreamCost(string History, int Calls, long? InputTokens, long? OutputTokens, double Milliseconds, int Rejected,
        IReadOnlyDictionary<string, int> Changes, IReadOnlyList<string> Served, double ReadMilliseconds);

    private sealed record Dream(string Corpus, int Generation, string Provider, string? Model, bool StandIn, IReadOnlyList<DreamCost> Costs,
        IReadOnlyList<Packet> Packets);

    /// <summary>What a reader's folder says of it. A stand-in says so, and nobody else's folder may.</summary>
    private sealed record ReaderCard(string Vendor, string Model, bool StandIn = false);

    /// <summary>What one call reported. A figure nobody reported is null, never zero.</summary>
    private sealed record Usage(int? Calls, long? InputTokens, long? OutputTokens, double? Milliseconds);

    internal static async Task<int> RunAsync(string[] args)
    {
        string? Value(string flag) => Array.IndexOf(args, flag) is >= 0 and var at && at + 1 < args.Length ? args[at + 1] : null;
        string Need(string flag) => Value(flag) ?? throw new ArgumentException($"{flag} needs a value.");
        var set = Value("--set") ?? DefaultSet;
        switch (Value("--handover"))
        {
            case "check": return await HandoverChecks.RunAsync();
            case "prepare":
                await PrepareAsync(set, Value("--writer") is { } w ? Enum.Parse<HandoverWriter>(w, ignoreCase: true) : HandoverWriter.Verbatim);
                return 0;
            case "dream":
                if (Need("--provider") == StandIn) throw new ArgumentException("A stand-in dreams only in 'smoke'.");
                await DreamAsync(set, Need("--provider"), Need("--model"));
                return 0;
            case "answer":
                await AnswerAsync(set, Need("--reader"), Need("--vendor"), Need("--provider"), Need("--model"), Value("--arm"));
                return 0;
            case "grade":
                await GradeAsync(set, args, show: args.Contains("--show"));
                return 0;
            case "smoke": return await SmokeAsync();
            case { } verb when verb.StartsWith("walk-", StringComparison.Ordinal): return await MemoryHandoverWalkBench.RunAsync(verb, args);
            default:
                Console.Error.WriteLine("--handover needs check, smoke, prepare, dream, answer or grade, or walk-paths, walk-dream, walk-read or walk-grade.");
                return 2;
        }
    }

    // ---- what a newcomer is handed

    private static async Task PrepareAsync(string set, HandoverWriter writer)
    {
        if (File.Exists(Path.Combine(set, "manifest.json")))
            throw new InvalidOperationException($"{set} already holds a set. Name another with --set: a set is never rewritten.");
        var histories = HandoverCorpus.Build();
        var packets = new List<Packet>();
        var costs = new List<Cost>();
        foreach (var history in histories)
        {
            var clock = Stopwatch.StartNew();
            var brief = await HandoverPackets.BriefAsync(history);
            var composing = clock.Elapsed.TotalMilliseconds;
            using var remembered = await HandoverPackets.Remembered.WriteAsync(history, writer, Path.Combine(set, ".work"));
            var memory = await remembered.ReadAsync();
            packets.Add(Save(set, history, "none", HandoverPackets.Prompt(history, null, null), 0, null));
            packets.Add(Save(set, history, "brief", HandoverPackets.Prompt(history, brief, null), brief.Characters, null));
            packets.Add(Save(set, history, "memory", HandoverPackets.Prompt(history, null, memory.Text), 0, memory));
            packets.Add(Save(set, history, "both", HandoverPackets.Prompt(history, brief, memory.Text), brief.Characters, memory));
            costs.Add(new(history.Id, history.Items.Count(), history.Items.Sum(i => i.Entry.Length), Round(remembered.WriteMilliseconds), 0,
                memory.Lookups, memory.Steps, Round(memory.Milliseconds), Round(composing), brief.WithinBound, brief.Omitted.Standing,
                brief.Omitted.Steps));
        }
        Sweep(set);
        Store(Path.Combine(set, "manifest.json"), new Manifest(HandoverCorpus.Digest(histories), writer.ToString().ToLowerInvariant(),
            HandoverPackets.Page, HandoverPackets.WalkSteps, new Agents.SessionContextOptions().PromptBudget, packets));
        Store(Path.Combine(set, "costs.json"), costs);
        Directory.CreateDirectory(Path.Combine(set, "answers"));
        Console.WriteLine($"{set}: {packets.Count} packets, corpus {HandoverCorpus.Digest(histories)}, writer {writer}");
        Console.WriteLine($"  written: {costs.Sum(c => c.Entries)} entries in {costs.Sum(c => c.WriteMilliseconds):F0} ms, no model call");
        Console.WriteLine($"  read: {costs.Sum(c => c.Lookups)} lookups, {costs.Sum(c => c.Steps)} steps in {costs.Sum(c => c.ReadMilliseconds):F0} ms");
        Reach(histories, packets);
    }

    private static async Task DreamAsync(string set, string provider, string? model)
    {
        var (manifest, histories) = Open(set);
        if (manifest.Writer != "verbatim")
            throw new InvalidOperationException("A dream reads current entries only, so a set that states what each change replaced is not dreamt over.");
        var generation = Enumerable.Range(1, 99).First(g => !File.Exists(DreamFile(set, g)));
        var arm = $"dream-{generation}";
        async Task<(Packet Packet, DreamCost Cost)> One(HandoverHistory history)
        {
            using var remembered = await HandoverPackets.Remembered.WriteAsync(history, HandoverWriter.Verbatim, Path.Combine(set, ".work"),
                b => Client(b, HandoverPackets.Dreaming.ClientName, provider, model));
            await remembered.DreamAsync();
            var dreamt = remembered.Dreamt!;
            var memory = await remembered.ReadDreamAsync();
            var brief = await HandoverPackets.BriefAsync(history);
            var packet = Save(set, history, arm, HandoverPackets.Prompt(history, brief, memory.Text), brief.Characters, memory);
            long? Sum(Func<TextUsage, long> of) => dreamt.Calls.All(c => c.Usage is not null) ? dreamt.Calls.Sum(c => of(c.Usage!)) : null;
            Console.WriteLine($"  {history.Id}: {dreamt.Calls.Length} calls, {dreamt.Changes.Length} changes, {memory.Entries} entries handed");
            return (packet, new(history.Id, dreamt.Calls.Length, Sum(u => u.InputTokens), Sum(u => u.OutputTokens),
                Round(remembered.DreamMilliseconds), dreamt.Calls.Sum(c => c.Rejected),
                dreamt.Changes.CountBy(c => c.Kind).ToDictionary(), dreamt.Tiers, Round(memory.Milliseconds)));
        }
        List<(Packet Packet, DreamCost Cost)> made = [];
        if (provider == StandIn) made.AddRange(await Task.WhenAll(histories.Select(h => Task.Run(() => One(h)))));
        else foreach (var history in histories) made.Add(await One(history));   // one at a time: each is timed, and one endpoint serves them all
        var packets = made.ConvertAll(m => m.Packet);
        var costs = made.ConvertAll(m => m.Cost);
        Sweep(set);
        Store(DreamFile(set, generation), new Dream(manifest.Corpus, generation, provider, model, provider == StandIn, costs, packets));
        Console.WriteLine($"{arm}: {packets.Count} packets, {costs.Sum(c => c.Calls)} calls, tokens {Told(costs.Select(c => c.InputTokens))} in " +
            $"{Told(costs.Select(c => c.OutputTokens))} out");
        Reach(histories, packets);
    }

    private static string DreamFile(string set, int generation) => Path.Combine(set, $"dream-{generation}.json");

    internal static void Client(LyntaiBuilder builder, string name, string provider, string? model)
    {
        if (provider == StandIn) builder.AddBridgeProvider(StandIn, (request, _) => Task.FromResult(HandoverStandIns.Dream(request)));
        else if (provider is "llama" or "claude-cli" or "codex-cli")
        {
            if (Environment.GetEnvironmentVariable("LYNTAI_PROVIDER_CMD") is { Length: > 0 })
                throw new InvalidOperationException("LYNTAI_PROVIDER_CMD puts a stub in a real maker's place. Clear it first.");
            // the answers stand in this repository's source, so a newcomer gets no tool, no settings and no server of the machine's
            var bare = new ClaudeCompletionOptions { Tools = [], SettingSources = [], StrictMcpConfig = true };
            builder.AddLlamaProvider(baseUrl: SweepDoubles.ChatBaseUrl, model: model).AddCodexCliProvider()
                .AddClaudeCliProvider(new ClaudeCliBackend { CompletionByConsumer = new Dictionary<string, ClaudeCompletionOptions> { [ProviderConsumers.Default] = bare } });
        }
        else throw new ArgumentException("--provider is llama, claude-cli or codex-cli.");
        builder.AddTextClient(name, c => c.UseCandidates(new ProviderCandidate(provider, model)));
    }

    private static Packet Save(string set, HandoverHistory history, string arm, string prompt, int brief, HandoverMemory? memory)
    {
        prompt = prompt.ReplaceLineEndings("\n");
        var file = $"packets/{history.Id}-{arm}.txt";
        var path = Path.Combine(set, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var stream = new FileStream(path, FileMode.CreateNew)) stream.Write(Encoding.UTF8.GetBytes(prompt));
        return new($"{history.Id}-{arm}", history.Id, arm, file, Sha(path), prompt.Length, brief, memory?.Text.Length ?? 0, memory?.Entries ?? 0,
            history.Questions.Where(q => q.Answerable).ToDictionary(q => q.Id, q => HandoverEvidence.Of(history, q, prompt)));
    }

    /// <summary>The set and today's histories, refused where the two differ: an answer to one corpus is no answer to another.</summary>
    private static (Manifest Manifest, IReadOnlyList<HandoverHistory> Histories) Open(string set)
    {
        var manifest = Load<Manifest>(Path.Combine(set, "manifest.json"));
        var histories = HandoverCorpus.Build();
        if (manifest.Corpus != HandoverCorpus.Digest(histories))
            throw new InvalidDataException($"{set} was made from corpus {manifest.Corpus}; this build holds {HandoverCorpus.Digest(histories)}.");
        return (manifest, histories);
    }

    private static List<Packet> Packets(string set, Manifest manifest, out List<Dream> dreams)
    {
        dreams = [.. Enumerable.Range(1, 99).Select(g => DreamFile(set, g)).TakeWhile(File.Exists).Select(Load<Dream>)];
        if (dreams.Any(d => d.Corpus != manifest.Corpus)) throw new InvalidDataException("A dream was made from another corpus.");
        List<Packet> packets = [.. manifest.Packets, .. dreams.SelectMany(d => d.Packets)];
        if (packets.FirstOrDefault(p => Sha(Path.Combine(set, p.File)) != p.Sha256) is { } changed)
            throw new InvalidDataException($"{changed.File} is not the text the set was made with.");
        return packets;
    }

    // ---- a newcomer's replies

    private static async Task AnswerAsync(string set, string reader, string vendor, string provider, string model, string? arm)
    {
        var (manifest, _) = Open(set);
        var services = new ServiceCollection();
        services.AddLyntai(b => Client(b, "newcomer", provider, model));
        await using var host = services.BuildServiceProvider();
        var client = host.GetRequiredService<ITextClientFactory>().Get("newcomer");
        var folder = Path.Combine(set, "answers", reader);
        Directory.CreateDirectory(folder);
        var card = Path.Combine(folder, "reader.json");
        if (!File.Exists(card)) Store(card, new ReaderCard(vendor, model));
        else if (Load<ReaderCard>(card) != new ReaderCard(vendor, model)) throw new InvalidOperationException($"{card} names another reader.");
        foreach (var packet in Packets(set, manifest, out _).Where(p => arm is null || p.Arm == arm))
        {
            var file = Path.Combine(folder, packet.Id + ".txt");
            if (File.Exists(file)) continue;
            var clock = Stopwatch.StartNew();
            var response = await client.CompleteAsync(new()
            {
                Messages = [new("user", await File.ReadAllTextAsync(Path.Combine(set, packet.File)))], TimeoutSeconds = 900,
            });
            if (response.Verdict != ProviderVerdict.Ok) throw new InvalidOperationException($"{packet.Id}: {response.Verdict} {response.Detail}");
            await File.WriteAllTextAsync(file, response.Text);
            Store(Path.Combine(folder, packet.Id + ".usage.json"),
                new Usage(1, response.Usage?.InputTokens, response.Usage?.OutputTokens, Round(clock.Elapsed.TotalMilliseconds)));
            Console.WriteLine($"  {packet.Id}: {clock.Elapsed.TotalSeconds:F1}s");
        }
    }

    // ---- the grades

    private static async Task<List<HandoverReader>> GradeAsync(string set, string[] args, bool show)
    {
        var (manifest, histories) = Open(set);
        var packets = Packets(set, manifest, out var dreams);
        var byId = histories.ToDictionary(h => h.Id);
        Console.WriteLine($"{set}: corpus {manifest.Corpus}, writer {manifest.Writer}, {packets.Count} packets");
        Reach(histories, packets);

        var readers = new List<HandoverReader>();
        foreach (var folder in Directory.GetDirectories(Path.Combine(set, "answers")).Order(StringComparer.Ordinal))
        {
            var card = Load<ReaderCard>(Path.Combine(folder, "reader.json"));
            var rows = new List<HandoverRow>();
            var usage = new Dictionary<string, List<Usage?>>();
            foreach (var packet in packets)
            {
                var file = new[] { ".txt", ".json", ".md" }.Select(e => Path.Combine(folder, packet.Id + e)).FirstOrDefault(File.Exists);
                if (file is null) continue;
                var replies = HandoverGrading.Read(await File.ReadAllTextAsync(file));
                foreach (var question in byId[packet.History].Questions)
                {
                    var answer = replies.GetValueOrDefault(question.Id);
                    var grade = HandoverGrading.Grade(question, answer);
                    rows.Add(new(packet.Arm, packet.History, question, grade));
                    if (show && grade.Outcome is HandoverOutcome.Wrong or HandoverOutcome.Invalid)
                        Console.WriteLine($"  {Path.GetFileName(folder)} {packet.Arm} {question.Id} {grade.Mistake}: said '{answer}', gold '{string.Join(", ", question.Gold)}'");
                }
                var spent = Path.Combine(folder, packet.Id + ".usage.json");
                if (!usage.TryGetValue(packet.Arm, out var calls)) usage[packet.Arm] = calls = [];
                calls.Add(File.Exists(spent) ? Load<Usage>(spent) : null);
            }
            var reader = new HandoverReader(Path.GetFileName(folder), card.Vendor, card.Model, card.StandIn, rows);
            readers.Add(reader);
            Print(reader, packets, usage);
        }

        Spent(set, packets, dreams);
        var order = Arms.OrderBy(a => a == "both").ThenBy(a => packets.Where(p => p.Arm == a).Sum(p => p.Characters)).ToList();
        var (arm, why) = HandoverBar.Recommend(readers, order);
        Console.WriteLine($"\nHand-over, cheapest first {string.Join(" < ", order)}: {(arm is null ? "NO VERDICT" : arm)} ({why})");
        double Size(string a, string h) => packets.Single(p => p.Arm == a && p.History == h).MemoryCharacters;
        var asleep = dreams.Any(d => d.StandIn) ? [] : dreams.Select(d => $"dream-{d.Generation}").ToList();
        var verdicts = new Dictionary<string, HandoverDream>();
        foreach (var reader in readers.Where(r => r.Arm("both").Count > 0))
        {
            var dream = HandoverBar.Dream(reader, [.. asleep.Where(d => reader.Arm(d).Count == reader.Arm("both").Count)], Size);
            verdicts[reader.Name] = dream;
            Console.WriteLine($"Dreaming, {reader.Name}: {(dream.Meets ? "meets the fixed-walk, per-character proxy only (D398 needs a fresh walk per token)" : "NOT MET, lacks " + string.Join("; ", dream.Missing))}");
        }
        if (readers.Count == 0) Console.WriteLine("No reader has answered yet.");

        if (args.Length > 0 && readers.Any(r => !r.StandIn))
        {
            var results = new BenchResults("handover", "answer-right", args);
            foreach (var reader in readers.Where(r => !r.StandIn))
            foreach (var row in reader.Rows.Where(r => r.Question.Answerable))
                results.Add($"{reader.Name}/{row.Arm}", row.Question.Id, row.Right);
            await results.WriteAsync();
        }
        Directory.CreateDirectory(Path.Combine(set, "grades"));
        await BenchResults.WriteNewAsync(Path.Combine(set, "grades", DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)),
            [JsonSerializer.Serialize(new
            {
                manifest.Corpus, manifest.Writer, code = BenchResults.GitCommit(), recommended = arm, why, dreaming = verdicts,
                readers = readers.Select(r => new
                {
                    r.Name, r.Vendor, r.Model, r.StandIn,
                    rows = r.Rows.Select(x => new { x.Arm, question = x.Question.Id, x.Question.Kind, outcome = x.Grade.Outcome.ToString(), x.Grade.Mistake }),
                }),
            }, Json)], ".json");
        return readers;
    }

    private static void Print(HandoverReader reader, List<Packet> packets, Dictionary<string, List<Usage?>> usage)
    {
        Console.WriteLine($"\n{reader.Name} ({reader.Vendor}, {reader.Model}){(reader.StandIn ? "  STAND-IN: checks the pipeline, is no result" : "")}");
        Console.WriteLine($"  {"arm",-9}{"right",8}{"wrong",8}{"unknown",9}{"unread.",9} | {"no answer: said so",18}{"made up",9} | {"tokens in",10}{"out",9}{"calls",9}{"seconds",9}");
        var arms = packets.Select(p => p.Arm).Distinct().Where(a => reader.Arm(a).Count > 0).ToList();
        foreach (var arm in arms)
        {
            var rows = reader.Arm(arm);
            var none = reader.Rows.Where(r => r.Arm == arm && !r.Question.Answerable).ToList();
            int Count(HandoverOutcome o) => rows.Count(r => r.Grade.Outcome == o);
            var calls = usage[arm];
            Console.WriteLine($"  {arm,-9}{$"{Count(HandoverOutcome.Right)}/{rows.Count}",8}{Count(HandoverOutcome.Wrong),8}{Count(HandoverOutcome.Unknown),9}" +
                $"{Count(HandoverOutcome.Invalid),9} | {none.Count(r => r.Grade.Outcome == HandoverOutcome.Unknown) + "/" + none.Count,18}{none.Count(r => r.Wrong),9} | " +
                $"{Told(calls.Select(u => u?.InputTokens)),10}{Told(calls.Select(u => u?.OutputTokens)),9}{Told(calls.Select(u => (long?)u?.Calls)),9}" +
                $"{(calls.All(u => u?.Milliseconds is not null) ? (calls.Sum(u => u!.Milliseconds!.Value) / 1000).ToString("F1", CultureInfo.InvariantCulture) : "unknown"),9}");
        }
        foreach (var arm in arms)
        {
            var rows = reader.Arm(arm);
            var kinds = string.Join("  ", rows.GroupBy(r => r.Question.Kind).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Count(r => r.Right)}/{g.Count()}"));
            var timeless = rows.Where(r => !r.Question.AsksWhen).ToList();
            var mistakes = string.Join(" ", rows.Where(r => r.Wrong).CountBy(r => r.Grade.Mistake!).OrderByDescending(m => m.Value).Select(m => $"{m.Key}={m.Value}"));
            Console.WriteLine($"  {arm,-9}{kinds}  | not asking when {timeless.Count(r => r.Right)}/{timeless.Count}  | wrong: {(mistakes.Length == 0 ? "-" : mistakes)}");
        }
        for (var i = 0; i < arms.Count; i++)
        for (var j = i + 1; j < arms.Count; j++)
        {
            var c = HandoverBar.Compare(reader, arms[j], arms[i]);
            Console.WriteLine($"  {c.Arm} against {c.Than}: +{c.Gained} -{c.Lost} of {c.Questions}, {BenchStats.Format(c.P)}, {c.WrongMore} more wrong, " +
                $"worse in {c.HistoriesDown} histories: {(reader.StandIn ? "not judged, a stand-in" : c.Clears ? "clears" : "does not clear")}");
        }
        if (HandoverBar.Unfit(reader, Arms) is { } unfit) Console.WriteLine($"  carries no verdict: {unfit}");
    }

    private static void Spent(string set, List<Packet> packets, List<Dream> dreams)
    {
        var costs = Load<List<Cost>>(Path.Combine(set, "costs.json"));
        Console.WriteLine($"\nBefore the newcomer: writing {costs.Sum(c => c.Entries)} entries {costs.Sum(c => c.WriteMilliseconds):F0} ms and {costs.Sum(c => c.WriteModelCalls)} model calls; " +
            $"briefs {costs.Sum(c => c.BriefMilliseconds):F0} ms; {costs.Sum(c => c.Lookups)} lookups {costs.Sum(c => c.ReadMilliseconds):F0} ms");
        foreach (var d in dreams)
            Console.WriteLine($"  dream-{d.Generation} by {d.Provider}/{d.Model ?? "-"}{(d.StandIn ? " STAND-IN" : "")}: {d.Costs.Sum(c => c.Calls)} calls, tokens {Told(d.Costs.Select(c => c.InputTokens))} in " +
                $"{Told(d.Costs.Select(c => c.OutputTokens))} out, {d.Costs.Sum(c => c.Milliseconds) / 1000:F1} s");
        foreach (var arm in packets.GroupBy(p => p.Arm))
            Console.WriteLine($"  handed in {arm.Key,-9}{arm.Sum(p => p.Characters),8} characters, of them brief {arm.Sum(p => p.BriefCharacters),6}, memory {arm.Sum(p => p.MemoryCharacters),6} in {arm.Sum(p => p.MemoryEntries),4} entries");
    }

    /// <summary>Whether each packet holds what settles each question. Real figures of the library, and no reader's score.</summary>
    private static void Reach(IReadOnlyList<HandoverHistory> histories, List<Packet> packets)
    {
        var kinds = histories.SelectMany(h => h.Questions).Where(q => q.Answerable).ToDictionary(q => q.Id, q => q.Kind);
        Console.WriteLine("\nIn hand, by question (all the evidence / only something misleading / neither). It is what a reader COULD answer from, not a score:");
        foreach (var arm in packets.GroupBy(p => p.Arm))
        {
            var rows = arm.SelectMany(p => p.Evidence).ToList();
            string Cell(IEnumerable<KeyValuePair<string, string>> of) => string.Join("/", new[] { "all", "trap", "none" }.Select(s => of.Count(r => r.Value == s)));
            Console.WriteLine($"  {arm.Key,-9}{Cell(rows),10} of {rows.Count} | " +
                string.Join("  ", rows.GroupBy(r => kinds[r.Key]).OrderBy(g => g.Key).Select(g => $"{g.Key} {Cell(g)}")));
        }
    }

    // ---- the pipeline, with nobody real in it

    private static async Task<int> SmokeAsync()
    {
        var set = Path.Combine(Path.GetDirectoryName(DefaultSet)!, $".smoke-{Guid.NewGuid():N}");
        var failures = new List<string>();
        void Check(bool holds, string what) { if (!holds) failures.Add(what); }
        Console.WriteLine("STAND-INS ONLY: this run checks that the parts fit. Nothing it prints of a reader or a dream is a result.\n");
        try
        {
            await PrepareAsync(set, HandoverWriter.Verbatim);
            await DreamAsync(set, StandIn, null);
            var (manifest, histories) = Open(set);
            var packets = Packets(set, manifest, out _);
            foreach (var (name, vendor, answer) in HandoverStandIns.Readers)
            {
                var folder = Path.Combine(set, "answers", name);
                Directory.CreateDirectory(folder);
                Store(Path.Combine(folder, "reader.json"), new ReaderCard(vendor, "scripted", StandIn: true));
                foreach (var packet in packets)
                {
                    var asked = histories.Single(h => h.Id == packet.History).Questions;
                    await File.WriteAllTextAsync(Path.Combine(folder, packet.Id + ".txt"), "Here it is:\n```json\n" + JsonSerializer.Serialize(new
                    {
                        answers = asked.Select(q => new { id = q.Id, answer = answer(q, packet.Evidence.GetValueOrDefault(q.Id, "none")) }),
                    }, Json) + "\n```\n");
                }
            }
            var readers = await GradeAsync(set, [], show: false);
            foreach (var arm in packets.Select(p => p.Arm).Distinct())
            {
                var evidence = packets.Where(p => p.Arm == arm).SelectMany(p => p.Evidence.Values).ToList();
                int Count(string reader, HandoverOutcome o) => readers.Single(r => r.Name == reader).Arm(arm).Count(r => r.Grade.Outcome == o);
                Check(Count("from-evidence", HandoverOutcome.Right) == evidence.Count(e => e == "all"), $"{arm}: right is not what the evidence allows");
                Check(Count("from-evidence", HandoverOutcome.Wrong) == evidence.Count(e => e == "trap"), $"{arm}: wrong is not what the traps invite");
                Check(Count("from-evidence", HandoverOutcome.Unknown) == evidence.Count(e => e == "none"), $"{arm}: unknown is not what is left");
                Check(Count("silent", HandoverOutcome.Unknown) == evidence.Count, $"{arm}: silence was not read as unknown");
                Check(Count("careless", HandoverOutcome.Wrong) == evidence.Count, $"{arm}: carelessness was not read as wrong");
            }
            Check(packets.Where(p => p.Arm == "none").All(p => p.Evidence.Values.All(e => e == "none")), "the empty hand-over holds evidence");
            Check(packets.Any(p => p.Arm == "dream-1" && File.ReadAllText(Path.Combine(set, p.File)).Contains("(refinement) ")), "no refinement reached a packet");
            Check(HandoverBar.Recommend(readers, Arms).Arm is null, "a stand-in carried a verdict");
            Check(readers.All(r => !HandoverBar.Dream(r, ["dream-1"], (_, _) => 1).Meets), "a stand-in met D398's bar");
        }
        finally { if (Directory.Exists(set)) Directory.Delete(set, recursive: true); }
        Console.WriteLine();
        await MemoryHandoverWalkBench.SmokeAsync(Check);
        foreach (var failure in failures) Console.WriteLine($"FAILED: {failure}");
        Console.WriteLine(failures.Count == 0 ? "\nsmoke: the pipeline holds, from history to verdict. STAND-INS ONLY, no result." : $"\nsmoke: {failures.Count} failed");
        return failures.Count == 0 ? 0 : 1;
    }

    // ---- files

    internal static string Told(IEnumerable<long?> figures)
    {
        var all = figures.ToList();
        return all.Count > 0 && all.All(f => f is not null) ? all.Sum()!.Value.ToString(CultureInfo.InvariantCulture) : "unknown";
    }

    internal static double Round(double milliseconds) => Math.Round(milliseconds, 1);
    private static string Sha(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
    internal static void Store<T>(string path, T value) => File.WriteAllText(path, JsonSerializer.Serialize(value, Json) + "\n");
    internal static T Load<T>(string path) => JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) ?? throw new InvalidDataException(path);

    /// <summary>Removes the scratch folder this command made, where nothing is left in it.</summary>
    private static void Sweep(string set)
    {
        var work = Path.Combine(set, ".work");
        if (Directory.Exists(work) && !Directory.EnumerateFileSystemEntries(work).Any()) Directory.Delete(work);
    }
}
