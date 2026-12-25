using System.Globalization;
using System.Text;
using Lyntai.Benchmarks;
using Lyntai.Memory;

namespace Lyntai.Tests.Memory.Corpus;

/// <summary>One arm of a divergent run: its readings, and the arm that is the same but for one option left off.</summary>
/// <param name="Name">The arm.</param>
/// <param name="Off">The arm it is compared with; null for one that is only ever a baseline.</param>
/// <param name="Readings">One per question.</param>
public sealed record DivergentArm(string Name, string? Off, IReadOnlyList<DivergentReading> Readings)
{
    /// <summary>What its store held; null in a run saved before it was counted.</summary>
    public DivergentStore? Store { get; init; }

    /// <summary>Why the arm was not seen doing what it is named for (<see cref="DivergentClaims"/>), or null when it was.</summary>
    public string? Unmet { get; init; }
}

/// <summary>One run, as saved and read back. It holds numbers and hashes, never the corpus' text.</summary>
/// <param name="Model">What embedded it.</param>
/// <param name="Corpus">A hash of the indexed text, so two runs over different corpora refuse to pair.</param>
/// <param name="Settings">The walk's bounds, spelled out, for the same reason.</param>
/// <param name="Commit">The commit measured, or null outside a repository.</param>
/// <param name="Evidence">False for a run over a stand-in embedder, which exercises the instrument and measures nothing.</param>
/// <param name="Arms">Its arms.</param>
public sealed record DivergentRun(string Model, string Corpus, string Settings, string? Commit, bool Evidence,
    IReadOnlyList<DivergentArm> Arms)
{
    /// <summary>What to type to run it again, its corpus directory by name alone.</summary>
    public string? Command { get; init; }

    /// <summary>What was indexed and asked, in counts: records and entries, links, inputs the embedder cut.</summary>
    public string? Holds { get; init; }
}

/// <summary>One of the four numbers read off what a walk reached, and which way is more divergent.</summary>
public sealed record DivergentMetric(string Name, bool HigherIsFurther, Func<DivergentReading, double?> Value)
{
    /// <summary>The four, in report order. The first page is not among them: it is a guard, not a goal.</summary>
    public static IReadOnlyList<DivergentMetric> All { get; } =
    [
        new("cosine above the store's", false, r => r.CosineLift),
        new("overlap with pure cosine", false, r => r.NearOverlap),
        new("new ground per entry", true, r => r.GroundPerEntry),
        new("share landing on hubs", false, r => r.HubShare),
    ];
}

/// <summary>Which way a metric moved, once noise is ruled out.</summary>
public enum DivergentMove
{
    /// <summary>The interval holds zero, or there were too few pairs to say.</summary>
    Unresolved,

    /// <summary>More divergent, past noise.</summary>
    Further,

    /// <summary>Less divergent, past noise.</summary>
    Nearer,
}

/// <summary>What the numbers support, by the rule in <see cref="DivergentComparison.Of"/>. It is a reading, not a decision:
/// a default moves by a numbered decision a person makes.</summary>
public enum DivergentVerdict
{
    /// <summary>Something moved further, nothing moved nearer, and a first-page drop is ruled out.</summary>
    ProposeOn,

    /// <summary>Nothing moved further past noise.</summary>
    KeepOff,

    /// <summary>The first page lost answers past noise, which no divergence buys back.</summary>
    FirstPageDropped,

    /// <summary>The metrics disagree, or the run is too small to say: to resolve a metric, or to rule out a first-page drop.</summary>
    Undecided,

    /// <summary>The option was not seen acting, so its numbers measure nothing about it (<see cref="DivergentComparison.Unmet"/>).</summary>
    Unmeasured,
}

/// <summary>One metric, paired over the questions both arms could score.</summary>
public sealed record DivergentChange(string Metric, int Pairs, double Off, double On, double Mean, double Low, double High,
    DivergentMove Move);

/// <summary>One option off against on, question by question.</summary>
public sealed record DivergentComparison(string Off, string On, int Questions, int Unpaired, int FirstPagePairs,
    double FirstPageOff, double FirstPageOn, int OnlyOff, int OnlyOn, double FirstPageP, double FirstPageLow,
    double ReachedOff, double ReachedOn, IReadOnlyList<DivergentChange> Changes, DivergentVerdict Verdict)
{
    /// <summary>How many walks the option changed in any entry or its order; null when the runs kept no walks.</summary>
    public int? WalksChanged { get; init; }

    /// <summary>Why the comparison measures nothing, or null when it does.</summary>
    public string? Unmet { get; init; }

    /// <summary>Fewer pairs than this resolve nothing: identical differences on a handful would read as certainty.</summary>
    public const int MinPairs = 20;

    /// <summary>The largest first-page drop a run may leave open and still propose an option.</summary>
    public const double FirstPageMargin = 0.02;

    /// <summary>The two-sided normal quantile for 5% shared among the four metrics, since any one of them may carry a verdict.</summary>
    private const double SharedZ = 2.497705;

    /// <summary>Pairs two arms by question and reads them. An option is proposed only when a metric moved further, none moved
    /// nearer, and the first page is shown not to have dropped by more than <see cref="FirstPageMargin"/>, which takes about a
    /// hundred answered questions even when none was lost. One not seen acting gets no reading at all.</summary>
    public static DivergentComparison Of(DivergentArm off, DivergentArm on)
    {
        var before = off.Readings.ToDictionary(r => r.Question, StringComparer.Ordinal);
        var after = on.Readings.ToDictionary(r => r.Question, StringComparer.Ordinal);
        var pairs = before.Keys.Where(after.ContainsKey).Order(StringComparer.Ordinal).Select(k => (Off: before[k], On: after[k])).ToList();

        var judged = pairs.Where(p => p.Off.FirstPageHit is not null && p.On.FirstPageHit is not null)
            .Select(p => (Off: p.Off.FirstPageHit!.Value, On: p.On.FirstPageHit!.Value)).ToList();
        var onlyOff = judged.Count(p => p.Off && !p.On);
        var onlyOn = judged.Count(p => !p.Off && p.On);
        var pageP = BenchStats.McNemarExact(onlyOff, onlyOn);
        var pageLow = BenchStats.PairedRateInterval(onlyOff, onlyOn, judged.Count).Low;

        var changes = DivergentMetric.All.Select(m => Change(m, pairs)).ToList();
        var further = changes.Any(c => c.Move == DivergentMove.Further);
        var nearer = changes.Any(c => c.Move == DivergentMove.Nearer);
        var changed = DivergentClaims.Changed(off, on);
        var unmet = off.Unmet ?? on.Unmet ?? (changed == 0 ? "every walk is the same entry for entry, so there is no difference to read" : null);
        var verdict = unmet is not null ? DivergentVerdict.Unmeasured
            : onlyOff > onlyOn && pageP < 0.05 ? DivergentVerdict.FirstPageDropped
            : changes.All(c => c.Pairs < MinPairs) ? DivergentVerdict.Undecided
            : !further ? DivergentVerdict.KeepOff
            : nearer || judged.Count < MinPairs || pageLow < -FirstPageMargin ? DivergentVerdict.Undecided
            : DivergentVerdict.ProposeOn;

        return new DivergentComparison(off.Name, on.Name, pairs.Count, before.Count + after.Count - (2 * pairs.Count), judged.Count,
            Mean(judged.Select(p => p.Off ? 1.0 : 0)), Mean(judged.Select(p => p.On ? 1.0 : 0)), onlyOff, onlyOn, pageP, pageLow,
            Mean(pairs.Select(p => (double)p.Off.Reached)), Mean(pairs.Select(p => (double)p.On.Reached)), changes, verdict)
        {
            WalksChanged = changed, Unmet = unmet,
        };
    }

    /// <summary>Every arm of one run against the arm it names.</summary>
    public static IReadOnlyList<DivergentComparison> Within(DivergentRun run)
    {
        var byName = run.Arms.ToDictionary(a => a.Name, StringComparer.Ordinal);
        return [.. run.Arms.Where(a => a.Off is not null && byName.ContainsKey(a.Off)).Select(a => Of(byName[a.Off!], a))];
    }

    /// <summary>The same arm in two runs, for a change made in code rather than by an option.</summary>
    /// <exception cref="InvalidOperationException">The runs differ in model, corpus, settings or standing, so a difference
    /// between them would not be the change's.</exception>
    public static IReadOnlyList<DivergentComparison> Between(DivergentRun before, DivergentRun after)
    {
        foreach (var (what, a, b) in new[]
                 {
                     ("model", before.Model, after.Model), ("corpus", before.Corpus, after.Corpus),
                     ("settings", before.Settings, after.Settings), ("evidence", $"{before.Evidence}", $"{after.Evidence}"),
                 })
            if (a != b) throw new InvalidOperationException($"The runs differ in {what} ('{a}' against '{b}'); they do not pair.");
        var later = after.Arms.ToDictionary(a => a.Name, StringComparer.Ordinal);
        return [.. before.Arms.Where(a => later.ContainsKey(a.Name)).Select(a =>
            Of(a with { Name = $"{a.Name} (before)" }, later[a.Name] with { Name = $"{a.Name} (after)" }))];
    }

    /// <summary>Slices of one plan as one run: the same arms over different corpora, their questions side by side.</summary>
    /// <exception cref="InvalidOperationException">The slices differ in more than their corpus, repeat one, or share a question
    /// key, so one question would stand for two.</exception>
    public static DivergentRun Pool(IReadOnlyList<DivergentRun> runs)
    {
        var first = runs[0];
        string Arms(DivergentRun r) => string.Join(", ", r.Arms.Select(a => a.Name));
        foreach (var run in runs)
            foreach (var (what, a, b) in new[]
                     {
                         ("model", first.Model, run.Model), ("settings", first.Settings, run.Settings), ("evidence", $"{first.Evidence}", $"{run.Evidence}"),
                         ("commit", first.Commit ?? "none", run.Commit ?? "none"), ("arms", Arms(first), Arms(run)),
                     })
                if (a != b) throw new InvalidOperationException($"The slices differ in {what} ('{a}' against '{b}'); they are not one run.");
        if (runs.DistinctBy(r => r.Corpus).Count() < runs.Count) throw new InvalidOperationException("Two of the slices are the same corpus.");
        if (runs.SelectMany(r => r.Arms[0].Readings).GroupBy(r => r.Question).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new InvalidOperationException($"Two slices ask a question under one key ('{twice.Key}').");

        DivergentArm Joined(int at)
        {
            var parts = runs.Select(r => r.Arms[at]).ToList();
            Dictionary<string, double> Sum(Func<DivergentStore, IEnumerable<KeyValuePair<string, double>>> of) =>
                parts.SelectMany(p => of(p.Store!)).GroupBy(k => k.Key).ToDictionary(g => g.Key, g => g.Sum(k => k.Value));
            var slice = parts.FindIndex(p => p.Unmet is not null);
            return parts[0] with
            {
                Readings = [.. parts.SelectMany(p => p.Readings)],
                Store = parts.Any(p => p.Store is null) ? null : new DivergentStore(
                    Sum(s => s.Edges.Select(e => KeyValuePair.Create(e.Key, (double)e.Value))).ToDictionary(e => e.Key, e => (int)e.Value),
                    Sum(s => s.Weights), parts.Sum(p => p.Store!.Taught), parts.All(p => p.Store!.Untouched)),
                Unmet = slice < 0 ? null : $"in slice {slice + 1}, {parts[slice].Unmet}",
            };
        }

        return first with
        {
            Corpus = BenchResults.Fingerprint(runs.Select(r => r.Corpus)), Arms = [.. first.Arms.Select((_, at) => Joined(at))],
            Command = null, Holds = $"{runs.Count} slices, {runs.Sum(r => r.Arms[0].Readings.Count)} questions: {string.Join(" | ", runs.Select(r => r.Holds))}",
        };
    }

    private static DivergentChange Change(DivergentMetric metric, IReadOnlyList<(DivergentReading Off, DivergentReading On)> pairs)
    {
        var both = pairs.Select(p => (Off: metric.Value(p.Off), On: metric.Value(p.On)))
            .Where(p => p.Off is not null && p.On is not null).Select(p => (Off: p.Off!.Value, On: p.On!.Value)).ToList();
        var (mean, low, high) = BenchStats.PairedMeanInterval([.. both.Select(p => p.On - p.Off)], SharedZ);
        var move = both.Count < MinPairs || (low <= 0 && high >= 0) ? DivergentMove.Unresolved
            : mean > 0 == metric.HigherIsFurther ? DivergentMove.Further : DivergentMove.Nearer;
        return new DivergentChange(metric.Name, both.Count, Mean(both.Select(p => p.Off)), Mean(both.Select(p => p.On)), mean, low, high, move);
    }

    private static double Mean(IEnumerable<double> values) => values.DefaultIfEmpty(0).Average();
}

/// <summary>A run or a pair of runs as Markdown, its conclusion left for a person.</summary>
public static class DivergentReport
{
    /// <summary>Renders the comparisons.</summary>
    public static string Render(string title, DivergentRun run, IReadOnlyList<DivergentComparison> comparisons)
    {
        var text = new StringBuilder();
        text.Append($"# {title}\n\n");
        if (!run.Evidence) text.Append("**Not evidence:** a stand-in embedder ran this, so the numbers only show that the instrument works.\n\n");
        text.Append($"- model: {run.Model}\n- corpus: {run.Corpus}\n- settings: {run.Settings}\n- commit: {run.Commit ?? "unknown"}\n");
        if (run.Holds is { } holds) text.Append($"- holds: {holds}\n");
        if (run.Command is { } command) text.Append($"- again: `{command}`\n");
        text.Append('\n');

        var arms = new List<string[]> { new[] { "arm", "questions", "first page", "reached", "cosine − store", "near overlap", "ground / entry", "ground / step", "on hubs" } };
        foreach (var arm in run.Arms)
        {
            string Of(Func<DivergentReading, double?> value, string format)
            {
                var held = arm.Readings.Select(value).OfType<double>().ToList();
                return held.Count == 0 ? "–" : held.Average().ToString(format, CultureInfo.InvariantCulture);
            }

            arms.Add([$"`{arm.Name}`", $"{arm.Readings.Count}", Of(r => r.FirstPageHit is { } hit ? hit ? 1 : 0 : null, Share),
                Of(r => r.Reached, "F1"), Of(r => r.CosineLift, "+0.000;-0.000;0.000"), Of(r => r.NearOverlap, Share),
                Of(r => r.GroundPerEntry, "F2"), Of(r => r.GroundPerStep, "F2"), Of(r => r.HubShare, Share)]);
        }

        Table(text, arms);
        Acted(text, run);

        foreach (var c in comparisons)
        {
            text.Append($"\n## `{c.On}` against `{c.Off}`\n\n");
            text.Append(CultureInfo.InvariantCulture, $"{c.Questions} paired question(s), {c.Unpaired} unpaired. First page {c.FirstPageOff.ToString(Share, CultureInfo.InvariantCulture)} → {c.FirstPageOn.ToString(Share, CultureInfo.InvariantCulture)} over "
                + $"{c.FirstPagePairs}: lost {c.OnlyOff}, gained {c.OnlyOn}, {BenchStats.Format(c.FirstPageP)}; the drop could be as large as "
                + $"{Math.Max(0, -c.FirstPageLow).ToString(Share, CultureInfo.InvariantCulture)}. Reached {c.ReachedOff:F1} → {c.ReachedOn:F1}."
                + $"{(c.WalksChanged is { } changed ? $" The walks differ in {changed}." : "")}\n\n");
            Table(text,
            [
                ["metric", "pairs", "off", "on", "difference", "interval", "reads"],
                .. c.Changes.Select(m => new[]
                {
                    m.Metric, $"{m.Pairs}", Fixed(m.Off), Fixed(m.On), m.Mean.ToString("+0.000;-0.000;0.000", CultureInfo.InvariantCulture),
                    $"[{Fixed(m.Low)}, {Fixed(m.High)}]", $"{m.Move}",
                }),
            ]);
            if (c.Unmet is { } why) text.Append($"\n**Not measured:** {why}.\n");
            text.Append($"\nBy the rule: **{(run.Evidence ? c.Verdict.ToString() : "nothing, this run is not evidence")}**.\n");
        }

        text.Append("\n## Conclusion\n\n_Left blank for whoever reads the numbers._\n");
        return text.ToString();
    }

    /// <summary>Each comparison in every slice of a pooled run: its verdict, first page and the four differences, `*` past noise.</summary>
    public static string Slices(IReadOnlyList<DivergentRun> runs)
    {
        var text = new StringBuilder("\n## Slice by slice\n\n_A difference marked `*` is past noise in that slice alone._\n");
        var bySlice = runs.Select(DivergentComparison.Within).ToList();
        for (var at = 0; at < bySlice[0].Count; at++)
        {
            text.Append($"\n`{bySlice[0][at].On}` against `{bySlice[0][at].Off}`:\n\n");
            Table(text,
            [
                ["slice", "questions", "first page lost / gained", .. DivergentMetric.All.Select(m => m.Name), "verdict"],
                .. bySlice.Select((slice, i) => (string[])
                [
                    runs[i].Corpus, $"{slice[at].Questions}", $"{slice[at].OnlyOff} / {slice[at].OnlyOn}",
                    .. slice[at].Changes.Select(c => c.Mean.ToString("+0.000;-0.000;0.000", CultureInfo.InvariantCulture) + (c.Move == DivergentMove.Unresolved ? "" : "*")),
                    $"{slice[at].Verdict}",
                ]),
            ]);
        }

        return text.ToString();
    }

    /// <summary>What each arm was seen doing: the links its store held, the kinds its walks went by, and the check it answers to.</summary>
    private static void Acted(StringBuilder text, DivergentRun run)
    {
        if (run.Arms.All(a => a.Store is null)) return;
        static string Counts(IEnumerable<(string Kind, double Count)> of, string format) => string.Join(", ", of.Where(k => k.Count > 0)
            .OrderBy(k => k.Kind, StringComparer.Ordinal).Select(k => $"{(k.Kind.Length == 0 ? "untyped" : k.Kind)} {k.Count.ToString(format, CultureInfo.InvariantCulture)}"));

        text.Append("\nWhat each arm was seen doing:\n\n");
        Table(text,
        [
            ["arm", "links in its store", "weight", "taught", "reached along, per walk", "seen acting"],
            .. run.Arms.Select(a => new[]
            {
                $"`{a.Name}`", Counts(a.Store?.Edges.Select(e => (e.Key, (double)e.Value)) ?? [], "F0"),
                (a.Store?.Weights.Values.Sum() ?? 0).ToString("F0", CultureInfo.InvariantCulture), $"{a.Store?.Taught}",
                Counts(a.Readings.SelectMany(r => r.Along ?? new Dictionary<string, int>()).GroupBy(k => k.Key)
                    .Select(g => (g.Key, g.Sum(k => k.Value) / (double)a.Readings.Count)), "F1"),
                a.Unmet is null ? "yes" : "NO",
            }),
        ]);
    }

    // a share as "40.0%"; the framework's own percent format puts a space before the sign
    private const string Share = "0.0%";

    private static string Fixed(double value) => value.ToString("F3", CultureInfo.InvariantCulture);

    // Markdown whose columns also line up on a console, which is where a run is read first
    private static void Table(StringBuilder text, IReadOnlyList<string[]> rows)
    {
        var widths = rows[0].Select((_, column) => Math.Max(4, rows.Max(r => r[column].Length))).ToArray();
        void Line(IEnumerable<string> cells) => text.Append("| ").AppendJoin(" | ", cells).Append(" |\n");
        IEnumerable<string> Padded(string[] cells) =>
            cells.Select((cell, column) => column == 0 ? cell.PadRight(widths[column]) : cell.PadLeft(widths[column]));

        Line(Padded(rows[0]));
        Line(widths.Select((width, column) => column == 0 ? new string('-', width) : new string('-', width - 1) + ":"));
        foreach (var row in rows.Skip(1)) Line(Padded(row));
    }
}

/// <summary>A sample of what the walks brought back, for a person to read: no measure says whether a far entry was worth meeting.
/// The arms' finds are mixed and unnamed until the key at the end, so a row is judged before its arm is known.</summary>
public static class DivergentSheet
{
    /// <summary>Entries shown a question. A walk brings twenty, and nobody reads twenty for each of eight arms.</summary>
    public const int PerQuestion = 10;

    /// <summary>Renders the sheet.</summary>
    /// <param name="run">The run read from.</param>
    /// <param name="questions">Each question's text, by the key its readings carry.</param>
    /// <param name="entries">Each entry's text, by its position.</param>
    /// <param name="count">Questions to show, taken evenly across the run.</param>
    public static string Render(DivergentRun run, IReadOnlyDictionary<string, string> questions, IReadOnlyList<string> entries, int count)
    {
        var asked = run.Arms.SelectMany(a => a.Readings).Where(r => r.Path is not null).Select(r => r.Question).Distinct().ToList();
        var shown = Enumerable.Range(0, Math.Min(count, asked.Count)).Select(i => asked[i * asked.Count / Math.Min(count, asked.Count)]);
        var text = new StringBuilder($"# What the walks brought back\n\n- corpus: {run.Corpus}\n- settings: {run.Settings}\n\n"
            + "Write what each entry brought before reading the key at the end.\n");
        var key = new StringBuilder("\n## Key: the arms that reached each row\n\n");
        var row = 0;
        foreach (var question in shown)
        {
            var reached = run.Arms.SelectMany(a => a.Readings.Where(r => r.Question == question && r.Path is not null)
                .SelectMany(r => r.Path!.Skip(1).SelectMany(step => step)).Distinct().Select(entry => (Entry: entry, Arm: a.Name))).ToLookup(p => p.Entry, p => p.Arm);
            text.Append($"\n## {Line(questions[question], 400)}\n\n| row | entry | what it brought |\n| --: | --- | --- |\n");
            // ordered by a hash, so neither the order nor what the cut leaves out follows an arm or a distance
            foreach (var found in reached.OrderBy(g => MemoryContentKey.Of($"{question}/{g.Key}"), StringComparer.Ordinal).Take(PerQuestion))
            {
                text.Append(CultureInfo.InvariantCulture, $"| {++row} | {Line(entries[found.Key], 240)} |  |\n");
                key.Append(CultureInfo.InvariantCulture, $"- {row}: {string.Join(", ", found)}\n");
            }
        }

        return text.Append(key).ToString();
    }

    private static string Line(string text, int most)
    {
        var flat = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Replace("|", "\\|", StringComparison.Ordinal);
        return flat.Length <= most ? flat : $"{flat[..most]}…";
    }
}
