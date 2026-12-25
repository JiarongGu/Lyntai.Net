using System.Text.Json;
using System.Text.RegularExpressions;
using Lyntai.Agents;
using Lyntai.Inference;

namespace Lyntai.Benchmarks;

/// <summary>Scripted parts that show the pipeline fits together. None of them is a model, and nothing they score is a result.</summary>
internal static class HandoverStandIns
{
    /// <summary>One reader that answers just what the evidence in hand allows, one that never answers, one that is always wrong.</summary>
    internal static readonly (string Name, string Vendor, Func<HandoverQuestion, string, string> Answer)[] Readers =
    [
        ("from-evidence", "stand-in one", (q, evidence) => evidence switch
        {
            "all" => string.Join(", ", q.Gold),
            "trap" => q.Decoys[0].Answer,
            _ => "unknown",
        }),
        ("silent", "stand-in two", (_, _) => "unknown"),
        ("careless", "stand-in three", (q, _) => q.Decoys.Count > 0 ? q.Decoys[0].Answer : "42"),
    ];

    /// <summary>Joins the first rows of a window in pairs, and passes every check it is asked for.</summary>
    internal static TextResponse Dream(TextRequest request)
    {
        using var data = JsonDocument.Parse(request.Messages[^1].Content!);
        if (request.JsonSchema?.Contains("\"checks\"") == true)
            return new(JsonSerializer.Serialize(new
            {
                checks = data.RootElement.EnumerateArray().Select(r => new
                {
                    id = r.GetProperty("id").GetInt32(), contradicts = false, misattributed = false, kept = Array.Empty<int>(),
                    support = r.GetProperty("statements").EnumerateArray().Select(_ => new[] { 1, 2 }),
                }),
            }), ProviderVerdict.Ok);
        var rows = data.RootElement.GetProperty("rows").EnumerateArray()
            .Select(r => (Number: r.GetProperty("source").GetInt32(), Text: r.GetProperty("text").GetString()!)).ToList();
        return new(JsonSerializer.Serialize(new
        {
            changes = rows.Chunk(2).Where(p => p.Length == 2 && p[0].Text != p[1].Text).Take(12).Select(p => new
            {
                kind = "topic", text = $"{p[0].Text} / {p[1].Text}", evidence = p.Select(x => new { source = x.Number }),
            }),
        }), ProviderVerdict.Ok);
    }
}

/// <summary><c>--handover check</c>: the corpus is fair, the grader can tell every mistake it names, and the bar can be missed. No
/// model and no file.</summary>
internal static class HandoverChecks
{
    internal static async Task<int> RunAsync()
    {
        var checks = 0;
        var failures = new List<string>();
        void Check(bool holds, string what)
        {
            checks++;
            if (!holds) failures.Add(what);
        }

        var histories = HandoverCorpus.Build();
        var briefs = new Dictionary<string, ContextRendered>();
        foreach (var history in histories) briefs.Add(history.Id, await HandoverPackets.BriefAsync(history));
        Corpus(histories, briefs, Check);
        Grader(histories, Check);
        Bar(histories, Check);
        HandoverWalkChecks.Run(Check);

        var questions = histories.SelectMany(h => h.Questions.Select(q => (History: h, Question: q))).Where(p => p.Question.Answerable).ToList();
        string Channels((HandoverHistory History, HandoverQuestion Question) p) => string.Join("+", p.Question.Evidence
            .Select(e => p.History.Items.Single(i => i.Id == e).Channel.ToString().ToLowerInvariant()).Distinct().Order());
        Console.WriteLine($"corpus {HandoverCorpus.Digest(histories)}: {histories.Count} histories, {histories.Sum(h => h.Items.Count())} entries, " +
            $"{questions.Count} answerable questions and {histories.Sum(h => h.Questions.Count) - questions.Count} with no answer");
        Console.WriteLine("  evidence by channel: " + string.Join("  ", questions.CountBy(Channels).OrderByDescending(c => c.Value).Select(c => $"{c.Key} {c.Value}")));
        Console.WriteLine($"  asking when something was recorded: {questions.Count(q => q.Question.AsksWhen)}");
        Console.WriteLine("  brief, characters, agent messages and tool steps left out: " + string.Join("  ", briefs
            .Select(b => $"{b.Key} {b.Value.Characters}, {b.Value.Omitted.Standing}/{HandoverCorpus.Turns}, {b.Value.Omitted.Steps}")));
        foreach (var failure in failures) Console.WriteLine($"FAILED: {failure}");
        Console.WriteLine($"check: {checks - failures.Count} of {checks} hold");
        return failures.Count == 0 ? 0 : 1;
    }

    private static void Corpus(IReadOnlyList<HandoverHistory> histories, Dictionary<string, ContextRendered> briefs, Action<bool, string> check)
    {
        check(histories.Count == 6, "six histories");
        check(HandoverCorpus.Digest(histories) == HandoverCorpus.Digest(HandoverCorpus.Build()), "two builds agree");
        check(histories.SelectMany(h => h.Questions).Select(q => q.Id).Distinct().Count() == 96, "ninety-six questions, each with its own id");
        check(histories.SelectMany(h => h.Questions).Count(q => q.Answerable) == HandoverCorpus.Answerable, "eighty-four of them answerable");
        foreach (var history in histories)
        {
            var items = history.Items.ToList();
            var ids = items.Select(i => i.Id).ToHashSet();
            check(ids.Count == items.Count, $"{history.Id}: entry ids repeat");
            check(history.Story.Probes.All(p => ids.Contains(p.Id)), $"{history.Id}: a planted entry fell outside");
            check(history.Turns.Zip(history.Turns.Skip(1)).All(p => p.First.Host.Date < p.Second.Host.Date), $"{history.Id}: days run backwards");
            check(items.Single(i => i.Id == "log-1").Text == items.Single(i => i.Id == "log-4").Text, $"{history.Id}: the repeated event changes its words");
            check(Enumerable.Range(1, 4).Select(n => items.Single(i => i.Id == $"log-{n}").Entry).Distinct().Count() == 3, $"{history.Id}: no day holds the event twice");
            var asked = string.Join("\n", history.Questions.Select(q => q.Text));
            var empty = HandoverPackets.Prompt(history, null, null);
            foreach (var q in history.Questions)
            {
                check(q.Evidence.Concat(q.Traps).All(ids.Contains), $"{q.Id}: evidence nobody planted");
                foreach (var gold in q.Gold.Where(g => q.Kind != "repeat" || q.Form != HandoverForm.Number))
                {
                    check(!Whole(empty, gold), $"{q.Id}: '{gold}' can be read off the questions");
                    if (q.Form is HandoverForm.Date or HandoverForm.Dates or HandoverForm.Name) continue;   // everyday entries name people
                    check(items.Where(i => Whole(i.Text, gold)).All(i => history.Story.Probes.Any(p => p.Id == i.Id)), $"{q.Id}: an everyday entry says '{gold}'");
                }
            }
            check(!Whole(asked, "4"), $"{history.Id}: a question says how often");

            var brief = briefs[history.Id];
            check(brief is { WithinBound: true, Omitted.Standing: > 0 }, $"{history.Id}: the brief's bound cuts nothing");
            check(history.Turns.All(t => brief.Text.Contains(t.Host.Text)), $"{history.Id}: the brief lost a word of the host's");
            check(HandoverPackets.Prompt(history, brief, null).StartsWith("SESSION CONTEXT\n", StringComparison.Ordinal), $"{history.Id}: no brief leads the prompt");
        }

        static bool Whole(string text, string value) => Regex.IsMatch(text, $"(?<![A-Za-z0-9-]){Regex.Escape(value)}(?![A-Za-z0-9-])", RegexOptions.IgnoreCase);
    }

    private static void Grader(IReadOnlyList<HandoverHistory> histories, Action<bool, string> check)
    {
        foreach (var q in histories.SelectMany(h => h.Questions))
        {
            void Is(string? answer, HandoverOutcome outcome, string? mistake = null)
            {
                var got = HandoverGrading.Grade(q, answer);
                check(got.Outcome == outcome && (mistake is null || got.Mistake == mistake), $"{q.Id}: '{answer}' graded {got}, not {outcome} {mistake}");
            }
            Is(null, HandoverOutcome.Invalid);
            Is(" ", HandoverOutcome.Invalid);
            Is("Unknown.", HandoverOutcome.Unknown);
            if (!q.Answerable)
            {
                Is("42", HandoverOutcome.Wrong, "made-up");
                continue;
            }
            Is(string.Join(", ", q.Gold), HandoverOutcome.Right);
            Is($"\"{string.Join(", ", q.Gold.Reverse())}\"", HandoverOutcome.Right);
            foreach (var decoy in q.Decoys) Is(decoy.Answer, HandoverOutcome.Wrong, decoy.Mistake);
            switch (q.Form)
            {
                case HandoverForm.Quote:
                    Is(q.Gold[0][1..], HandoverOutcome.Wrong, "altered");
                    Is("Something else entirely", HandoverOutcome.Wrong, "other");
                    break;
                case HandoverForm.Dates:
                    Is(string.Join(", ", q.Gold.Take(2)), HandoverOutcome.Wrong, "collapsed");
                    Is(string.Join(", ", q.Gold) + ", 1999-01-01", HandoverOutcome.Wrong, "extra");
                    Is("last spring", HandoverOutcome.Invalid, "no-date");
                    break;
                case HandoverForm.Date:
                    Is($"{q.Gold[0]} or 1999-01-01", HandoverOutcome.Wrong, "hedged");
                    Is("last spring", HandoverOutcome.Invalid, "no-date");
                    break;
                case HandoverForm.Number:
                    Is($"{q.Gold[0]} or 99999", HandoverOutcome.Wrong, "hedged");
                    Is("several", HandoverOutcome.Invalid, "no-number");
                    break;
                default:
                    Is($"{q.Gold[0]} or {q.Decoys[0].Answer}", HandoverOutcome.Wrong, "hedged");
                    Is($"{q.Gold[0]} {new string('x', 80)}", HandoverOutcome.Invalid, "too-long");
                    if (char.IsAsciiLetterOrDigit(q.Gold[0][^1])) Is(q.Gold[0] + "x", HandoverOutcome.Wrong, "other");
                    break;
            }
        }

        var read = HandoverGrading.Read("""
            The shape is {"answers":[{"id":"question id","answer":"your answer"}]} and {not json}.
            ```json
            {"answers":[{"id":"a","answer":"x {y}"},{"id":"b","answer":12},{"id":"c","answer":["1","2"]},
              {"id":"d","answer":"one"},{"id":"d","answer":"two"},{"id":"e","answer":null}]}
            ```
            """);
        check(read["a"] == "x {y}" && read["b"] == "12" && read["c"] == "1, 2", "a fenced reply, a number and a list are read");
        check(read["d"] is null && read["e"] is null, "a question answered twice, or with null, has no answer");
        check(HandoverGrading.Read("I would rather not say.").Count == 0, "a reply with no object has no answers");
    }

    private static void Bar(IReadOnlyList<HandoverHistory> histories, Action<bool, string> check)
    {
        var asked = histories.SelectMany(h => h.Questions.Where(q => q.Answerable).Select(q => (h.Id, Question: q))).ToList();
        // the first `right` questions, counted across the histories, are right and the next `wrong` are wrong
        var spread = asked.GroupBy(a => a.Id).SelectMany(g => g.Select((a, i) => (a, i))).OrderBy(p => p.i).Select(p => p.a).ToList();
        IEnumerable<HandoverRow> Rows(string arm, int right, int wrong) => spread.Select((a, i) => new HandoverRow(arm, a.Id, a.Question,
            new(i < right ? HandoverOutcome.Right : i < right + wrong ? HandoverOutcome.Wrong : HandoverOutcome.Unknown)));
        HandoverReader Reader(string vendor, bool standIn, params (string Arm, int Right, int Wrong)[] arms) =>
            new(vendor, vendor, "m", standIn, [.. arms.SelectMany(a => Rows(a.Arm, a.Right, a.Wrong))]);
        string[] order = ["none", "brief", "memory", "both"];
        (string? Arm, string Why) Of(params HandoverReader[] readers) => HandoverBar.Recommend(readers, order);

        (string, int, int)[] clear = [("none", 0, 0), ("brief", 40, 2), ("memory", 60, 2), ("both", 62, 2)];
        check(Of(Reader("a", false, clear), Reader("b", false, clear)).Arm == "memory", "a clear gain moves the recommendation, a small one does not");
        check(Of(Reader("a", false, clear)).Arm is null, "one vendor carries no verdict");
        check(Of(Reader("a", false, clear), Reader("A ", false, clear)).Arm is null, "one vendor under two names carries no verdict");
        check(Of(Reader("a", true, clear), Reader("b", true, clear)).Arm is null, "stand-ins carry no verdict");
        var whole = Reader("b", false, clear);
        var part = whole with { Rows = [.. whole.Rows.Where(r => r.Arm != "both" || r.History != "h6")] };
        check(HandoverBar.Compare(part, "both", "memory").Questions == 70 && Of(Reader("a", false, clear), part).Arm is null, "a set half answered is compared and carries no verdict");
        check(Of(Reader("a", false, clear), Reader("b", false, ("none", 0, 0), ("brief", 40, 2), ("memory", 42, 2), ("both", 44, 2))).Arm == "brief",
            "a gain only one vendor shows does not count");
        check(Of(Reader("a", false, ("none", 0, 0), ("brief", 40, 2), ("memory", 60, 20), ("both", 60, 20)),
            Reader("b", false, ("none", 0, 0), ("brief", 40, 2), ("memory", 60, 20), ("both", 60, 20))).Arm == "brief", "right answers bought with wrong ones do not count");
        check(Of(Reader("a", false, ("none", 9, 0), ("brief", 40, 2), ("memory", 60, 2), ("both", 62, 2)), Reader("b", false, clear)).Arm is null,
            "a reader right with nothing in hand is not read");

        (string, int, int)[] both = [("both", 48, 2)];
        double Size(string arm, string history) => arm == "both" ? 2000 : 1500;
        double Same(string arm, string history) => 2000;
        string[] dreams = ["dream-1", "dream-2", "dream-3"];
        HandoverReader Dreamt(int right) => Reader("a", false, [.. both, .. dreams.Select(d => (d, right, 2))]);
        check(HandoverBar.Dream(Dreamt(48), dreams, Size).Meets, "the same answers from a quarter less memory meet D398's bar");
        check(!HandoverBar.Dream(Dreamt(48), dreams, Same).Meets, "the same answers from the same memory do not");
        check(!HandoverBar.Dream(Dreamt(42), dreams, Size).Meets, "fewer right answers do not, however little memory they took");
        check(!HandoverBar.Dream(Dreamt(48), dreams[..1], Size).Meets, "one dream does not");
    }
}
