using System.Text.Json;

namespace Lyntai.Tests.Memory.Corpus;

/// <summary>The divergent read's instrument: what it counts, and when it refuses to say.</summary>
public class DivergentReadingTests
{
    private static float[] At(double degrees) =>
        [(float)Math.Cos(degrees * Math.PI / 180), (float)Math.Sin(degrees * Math.PI / 180)];

    private static DivergentReading Reading(int i, bool hit = true, double cosine = 0.5, double overlap = 0.5, double ground = 1,
        double hubs = 0.5) => new($"q{i}", hit, 10, cosine + (i % 5 * 0.01), 0.4, overlap, 1, hubs) { GroundPerEntry = ground / 10 };

    private static DivergentArm Walked(string name, Func<int, (int[] First, int[] Then, string Along)> of, DivergentStore? store = null) =>
        new(name, null, [.. Enumerable.Range(0, 40).Select(i =>
        {
            var (first, then, along) = of(i);
            return Reading(i) with { Path = [first, then], Along = new Dictionary<string, int> { [along] = then.Length } };
        })]) { Store = store };

    private static DivergentStore Store(int resembles, double follows = 10, int taught = 0, bool untouched = true) =>
        new(new Dictionary<string, int> { ["resembles"] = resembles, ["follows"] = 10 },
            new Dictionary<string, double> { ["resembles"] = resembles, ["follows"] = follows }, taught, untouched);

    private static DivergentArm Arm(string name, Func<int, DivergentReading> of, int count = 40, string? off = null) =>
        new(name, off, [.. Enumerable.Range(0, count).Select(of)]);

    [Fact]
    public void A_walk_is_scored_beyond_its_first_page_only()
    {
        var space = new DivergentSpace([At(0), At(10), At(60), At(90)], ["a", "a", "b", "c"], hubNeighbours: 1);

        var reading = space.Measure(new DivergentWalk("q", [0], [[1, 2], [3]]), At(0), new HashSet<int> { 0 }, nearest: 2);

        Assert.True(reading.FirstPageHit);
        Assert.Equal(3, reading.Reached);
        Assert.Equal((Math.Cos(Math.PI / 18) + 0.5 + 0) / 3, reading.MeanCosine!.Value, 5);
        Assert.Equal((1 + Math.Cos(Math.PI / 18) + 0.5 + 0) / 4, reading.StoreCosine, 5);
        Assert.Equal(1 / 3.0, reading.NearOverlap!.Value, 5);
        // entry 1 shares the first page's record, so two steps met two new ones
        Assert.Equal(1, reading.GroundPerStep, 5);
        Assert.Equal(2 / 3.0, reading.GroundPerEntry!.Value, 5);
        Assert.Equal([[0], [1, 2], [3]], reading.Path!);
    }

    [Fact] // per step, the second walk would read as twice as divergent for reaching the same entries sooner
    public void New_ground_is_counted_per_entry_so_a_walk_that_fills_up_sooner_gains_nothing()
    {
        var space = new DivergentSpace([At(0), At(10), At(60), At(90)], ["a", "b", "c", "d"], hubNeighbours: 1);

        var slow = space.Measure(new DivergentWalk("q", [0], [[1], [2, 3]]), At(0), null, nearest: 2);
        var fast = space.Measure(new DivergentWalk("q", [0], [[1, 2, 3]]), At(0), null, nearest: 2);

        Assert.Equal(2, fast.GroundPerStep / slow.GroundPerStep, 5);
        Assert.Equal(slow.GroundPerEntry, fast.GroundPerEntry);
        Assert.Contains(DivergentMetric.All, m => m.Name == "new ground per entry" && m.Value(fast) == fast.GroundPerEntry);
    }

    [Fact]
    public void A_walk_that_went_nowhere_scores_no_distance_and_no_ground()
    {
        var space = new DivergentSpace([At(0), At(90)], ["a", "b"], hubNeighbours: 1);

        var reading = space.Measure(new DivergentWalk("q", [0], []), At(0), null, nearest: 1);

        Assert.Null(reading.FirstPageHit);
        Assert.Null(reading.MeanCosine);
        Assert.Null(reading.CosineLift);
        Assert.Null(reading.HubShare);
        Assert.Equal(0, reading.GroundPerStep);
    }

    [Fact]
    public void A_hub_is_the_entry_the_others_are_near_and_not_one_a_graph_linked()
    {
        // a centre and six spokes: every spoke's nearest is the centre
        float[] Spoke(int axis) { var v = new float[7]; v[0] = 1; v[axis] = 1; return v; }
        float[] centre = [1, 0, 0, 0, 0, 0, 0];
        var space = new DivergentSpace([centre, .. Enumerable.Range(1, 6).Select(Spoke)],
            [.. Enumerable.Range(0, 7).Select(i => $"r{i}")], hubNeighbours: 1);

        Assert.True(space.IsHub(0));
        Assert.Equal(1, space.Hubs);
        Assert.Equal(6, space.Occurrences[0]);
    }

    [Fact]
    public void An_option_that_goes_further_and_keeps_the_first_page_is_proposed()
    {
        static DivergentReading Further(int i) => Reading(i, hubs: 0.2 + (i % 3 * 0.01));
        var comparison = DivergentComparison.Of(Arm("off", i => Reading(i), 120), Arm("on", Further, 120));

        Assert.Equal(DivergentMove.Further, comparison.Changes.Single(c => c.Metric == "share landing on hubs").Move);
        Assert.Equal(DivergentVerdict.ProposeOn, comparison.Verdict);

        // forty questions with no answer lost still leave room for a drop of nearly five points
        var small = DivergentComparison.Of(Arm("off", i => Reading(i)), Arm("on", Further));
        Assert.Equal((0, 0), (small.OnlyOff, small.OnlyOn));
        Assert.InRange(small.FirstPageLow, -0.05, -0.04);
        Assert.Equal(DivergentVerdict.Undecided, small.Verdict);
    }

    [Fact]
    public void Losing_first_page_answers_outweighs_any_divergence()
    {
        var comparison = DivergentComparison.Of(Arm("off", i => Reading(i)), Arm("on", i => Reading(i, hit: i >= 12, hubs: 0.1)));

        Assert.Equal(12, comparison.OnlyOff);
        Assert.Equal(DivergentVerdict.FirstPageDropped, comparison.Verdict);
    }

    [Fact]
    public void No_movement_keeps_the_option_off_and_metrics_that_disagree_leave_it_undecided()
    {
        var off = Arm("off", i => Reading(i));

        Assert.Equal(DivergentVerdict.KeepOff, DivergentComparison.Of(off, Arm("on", i => Reading(i))).Verdict);
        Assert.Equal(DivergentVerdict.Undecided, DivergentComparison.Of(off, Arm("on", i => Reading(i, overlap: 0.8, hubs: 0.1))).Verdict);
    }

    [Fact]
    public void Too_few_pairs_resolve_nothing_however_large_the_difference()
    {
        var comparison = DivergentComparison.Of(Arm("off", i => Reading(i), 5), Arm("on", i => Reading(i, hubs: 0), 5));

        Assert.All(comparison.Changes, c => Assert.Equal(DivergentMove.Unresolved, c.Move));
        Assert.Equal(DivergentVerdict.Undecided, comparison.Verdict);
    }

    [Fact]
    public void An_option_seen_not_to_act_gets_no_verdict_and_the_report_says_why()
    {
        var off = Walked("off", i => ([i], [i + 1], "follows"));
        var same = DivergentComparison.Of(off, Walked("on", i => ([i], [i + 1], "follows")));
        var moved = DivergentComparison.Of(off, Walked("on", i => ([i], [i + 2], "follows")));
        var broken = DivergentComparison.Of(off with { Unmet = "its store moved" }, Walked("on", i => ([i], [i + 2], "follows")));

        Assert.Equal((DivergentVerdict.Unmeasured, 0), (same.Verdict, same.WalksChanged));
        Assert.Equal((DivergentVerdict.KeepOff, 40), (moved.Verdict, moved.WalksChanged));
        Assert.Equal((DivergentVerdict.Unmeasured, "its store moved"), (broken.Verdict, broken.Unmet));
        Assert.Contains("its store moved", DivergentReport.Render("t", new DivergentRun("m", "c", "s", null, true, [off]), [broken]));
    }

    [Fact]
    public void Each_arm_must_be_seen_doing_what_it_is_named_for()
    {
        var follows = Walked("w", i => ([i], [i + 1, i + 2], "follows"), Store(20));
        var resembles = Walked("e", i => ([i], [i + 1, i + 2], "resembles"), Store(20));

        Assert.Null(DivergentClaims.Wanders(follows));
        Assert.NotNull(DivergentClaims.Wanders(resembles));
        Assert.Null(DivergentClaims.WalksResemblance(resembles));
        Assert.NotNull(DivergentClaims.WalksResemblance(follows));

        Assert.NotNull(DivergentClaims.MovesFirstPages(follows, follows));
        Assert.Null(DivergentClaims.MovesFirstPages(follows, Walked("h", i => ([i + (i % 2)], [i + 1], "follows"))));

        var cap = new Dictionary<string, int> { ["follows"] = 1 };
        Assert.Null(DivergentClaims.Caps(follows, Walked("k", i => ([i], [i + 1], "follows")), cap));
        Assert.NotNull(DivergentClaims.Caps(follows, follows, cap));                                    // over the cap
        Assert.NotNull(DivergentClaims.Caps(follows, follows, new Dictionary<string, int> { ["follows"] = 9 }));   // never binds

        Assert.Null(DivergentClaims.LinksLess(follows, follows with { Store = Store(12) }));
        Assert.NotNull(DivergentClaims.LinksLess(follows, follows));
        Assert.NotNull(DivergentClaims.LinksLess(follows, follows with { Store = Store(0) }));

        Assert.Null(DivergentClaims.Strengthens(follows, follows with { Store = Store(20, follows: 14) }));
        Assert.NotNull(DivergentClaims.Strengthens(follows, follows));
        Assert.NotNull(DivergentClaims.Taught(follows));
        Assert.Null(DivergentClaims.Taught(follows with { Store = Store(20, taught: 3) }));
        Assert.NotNull(DivergentClaims.LeftAlone(follows with { Store = Store(20, untouched: false) }));
    }

    [Fact] // a saved run is what --compare reads, so what the checks rest on has to survive the trip
    public void A_saved_run_reads_back_whole_and_one_saved_before_the_checks_still_reads()
    {
        var run = new DivergentRun("m", "c", "s", null, true, [Walked("w", i => ([i], [i + 1], "follows"), Store(20)) with { Unmet = "x" }]);

        var back = JsonSerializer.Deserialize<DivergentRun>(JsonSerializer.Serialize(run))!;
        Assert.Equal(run.Arms[0].Readings[3].Path!, back.Arms[0].Readings[3].Path!);
        Assert.Equal(("x", 20, 1), (back.Arms[0].Unmet, back.Arms[0].Store!.Edges["resembles"], back.Arms[0].Readings[3].Along!["follows"]));

        var old = JsonSerializer.Deserialize<DivergentRun>("""
            {"Model":"m","Corpus":"c","Settings":"s","Commit":null,"Evidence":true,"Arms":[{"Name":"w","Off":null,"Readings":[
            {"Question":"q","FirstPageHit":true,"Reached":3,"MeanCosine":0.5,"StoreCosine":0.4,"NearOverlap":0.1,"GroundPerStep":1,"HubShare":0}]}]}
            """)!;
        Assert.Null(Assert.Single(DivergentComparison.Between(old, old)).WalksChanged);
    }

    [Fact]
    public void Two_runs_over_different_corpora_do_not_pair()
    {
        var run = new DivergentRun("m", "aaa", "s", null, true, [Arm("wander", i => Reading(i))]);

        Assert.Throws<InvalidOperationException>(() => DivergentComparison.Between(run, run with { Corpus = "bbb" }));
        Assert.Single(DivergentComparison.Between(run, run));
    }

    [Fact]
    public void Slices_of_one_plan_pool_into_one_run_and_anything_else_is_refused()
    {
        DivergentRun Slice(string corpus, string prefix) => new("m", corpus, "s", "c", true,
        [
            Arm("wander", i => Reading(i) with { Question = $"{prefix}{i}" }),
            Arm("wander+x", i => Reading(i) with { Question = $"{prefix}{i}" }) with { Off = "wander" },
        ]);
        var (a, b) = (Slice("aaa", "a"), Slice("bbb", "b"));

        var pooled = DivergentComparison.Pool([a, b]);

        Assert.Equal(a.Arms[0].Readings.Count + b.Arms[0].Readings.Count, Assert.Single(DivergentComparison.Within(pooled)).Questions);
        Assert.Equal(2, DivergentReport.Slices([a, b]).Split('\n').Count(l => l.StartsWith("| aaa", StringComparison.Ordinal) || l.StartsWith("| bbb", StringComparison.Ordinal)));
        // an arm that did nothing in one slice measures nothing about it over both
        var idle = b with { Arms = [b.Arms[0], b.Arms[1] with { Unmet = "it never acted" }] };
        Assert.Contains("slice 2", Assert.Single(DivergentComparison.Within(DivergentComparison.Pool([a, idle]))).Unmet, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => DivergentComparison.Pool([a, a with { Settings = "other" }]));
        Assert.Throws<InvalidOperationException>(() => DivergentComparison.Pool([a, Slice("aaa", "b")]));
        Assert.Throws<InvalidOperationException>(() => DivergentComparison.Pool([a, Slice("bbb", "a")]));
    }

    [Fact]
    public void A_report_leaves_its_conclusion_blank_and_says_when_it_is_not_evidence()
    {
        var run = new DivergentRun("m", "aaa", "s", null, false, [Arm("off", i => Reading(i)), Arm("on", i => Reading(i), off: "off")]);

        var report = DivergentReport.Render("t", run, DivergentComparison.Within(run));

        Assert.Contains("Not evidence", report);
        Assert.Contains("`on` against `off`", report);
        Assert.Contains("Left blank", report);
    }

    [Fact]
    public void A_reports_tables_line_up_and_write_a_share_without_a_gap()
    {
        var run = new DivergentRun("m", "aaa", "s", null, true, [Arm("off", i => Reading(i)), Arm("a-much-longer-arm", i => Reading(i), off: "off")]);

        var lines = DivergentReport.Render("t", run, DivergentComparison.Within(run)).Split('\n');

        var tables = lines.Select((line, at) => (line, at)).Where(l => l.line.StartsWith('|'))
            .GroupBy(l => Array.FindIndex(lines, l.at, x => !x.StartsWith('|'))).ToList();
        Assert.Equal(2, tables.Count);
        Assert.All(tables, table => Assert.Single(table.Select(l => l.line.Length).Distinct()));
        Assert.Contains("50.0%", tables[0].Last().line);
        Assert.DoesNotContain(lines, l => l.Contains(" %"));
    }

    [Fact]
    public void A_sheet_to_read_names_no_arm_before_its_key_and_gives_every_row_there()
    {
        var run = new DivergentRun("m", "c", "s", null, true,
            [Walked("near-arm", i => ([i], [i + 1, i + 2], "follows")), Walked("far-arm", i => ([i], [i + 2, i + 3], "cites"))]);
        var questions = run.Arms[0].Readings.ToDictionary(r => r.Question, r => $"asks {r.Question}");
        string[] entries = [.. Enumerable.Range(0, 200).Select(i => $"entry {i} | with\na bar")];

        var sheet = DivergentSheet.Render(run, questions, entries, 3);

        var parts = sheet.Split("## Key");
        Assert.DoesNotContain("-arm", parts[0]);
        var rows = parts[0].Split('\n').Where(l => l.StartsWith("| ") && char.IsDigit(l[2])).ToList();
        var key = parts[1].Split('\n').Where(l => l.StartsWith("- ")).ToList();
        Assert.Equal(9, rows.Count); // three questions, three entries each: the shared one is read once
        Assert.Equal(rows.Count, key.Count);
        Assert.Equal(3, key.Count(l => l.Contains("near-arm, far-arm")));
        Assert.All(rows, l => Assert.Contains("\\| with a bar", l));
        Assert.Equal(sheet, DivergentSheet.Render(run, questions, entries, 3));
    }
}
