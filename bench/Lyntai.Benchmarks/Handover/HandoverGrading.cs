using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lyntai.Benchmarks;

/// <summary><see cref="Invalid"/> is a reply no rule can read: missing, repeated, or in another shape. It is never counted as "I
/// don't know". <see cref="Unsupported"/> is a right answer whose named entries do not show it; only a walk is asked to name any.</summary>
internal enum HandoverOutcome { Right, Wrong, Unknown, Invalid, Unsupported }

/// <param name="Mistake">Which wrong answer it was, or why it could not be read.</param>
internal sealed record HandoverGrade(HandoverOutcome Outcome, string? Mistake = null);

/// <summary>Grades a newcomer's reply by rule alone: no model judges another here.</summary>
internal static partial class HandoverGrading
{
    /// <summary>How much an answer may say beside the value before it stops being an answer.</summary>
    private const int Slack = 60;

    private static readonly HashSet<string> NotKnown = ["unknown", "未知", "不知道", "无法确定", "n/a"];

    /// <summary>Every answer in a reply, by question. A question answered twice, or in a shape that is no text, maps to null. The
    /// object may sit among other text, and of several the one with the most answers counts.</summary>
    internal static IReadOnlyDictionary<string, string?> Read(string reply)
    {
        var best = new Dictionary<string, string?>();
        var bytes = Encoding.UTF8.GetBytes(reply);
        for (var at = Array.IndexOf(bytes, (byte)'{'); at >= 0; at = Array.IndexOf(bytes, (byte)'{', at + 1))
        {
            JsonDocument? doc;
            try
            {
                var reader = new Utf8JsonReader(bytes.AsSpan(at), isFinalBlock: true, default);
                if (!JsonDocument.TryParseValue(ref reader, out doc)) continue;
            }
            catch (JsonException) { continue; }
            using (doc)
            {
                if (!doc.RootElement.TryGetProperty("answers", out var rows) || rows.ValueKind != JsonValueKind.Array) continue;
                var read = new Dictionary<string, string?>();
                foreach (var row in rows.EnumerateArray())
                {
                    if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("id", out var id) ||
                        id.ValueKind != JsonValueKind.String) continue;
                    var text = row.TryGetProperty("answer", out var answer) ? Say(answer) : null;
                    if (!read.TryAdd(id.GetString()!, text)) read[id.GetString()!] = null;
                }
                if (read.Count > best.Count) best = read;
            }
        }
        return best;
    }

    internal static string? Say(JsonElement answer) => answer.ValueKind switch
    {
        JsonValueKind.String => answer.GetString(),
        JsonValueKind.Number => answer.GetRawText(),
        JsonValueKind.Array when answer.EnumerateArray().All(a => a.ValueKind == JsonValueKind.String) =>
            string.Join(", ", answer.EnumerateArray().Select(a => a.GetString())),
        _ => null,
    };

    internal static HandoverGrade Grade(HandoverQuestion question, string? answer)
    {
        if (string.IsNullOrWhiteSpace(answer)) return new(HandoverOutcome.Invalid, "missing");
        var said = Plain(answer);
        if (NotKnown.Contains(said)) return new(HandoverOutcome.Unknown);
        if (!question.Answerable) return new(HandoverOutcome.Wrong, "made-up");
        return question.Form switch
        {
            HandoverForm.Number => One(question, [.. Digits().Matches(said).Select(m => m.Value).Distinct()], "no-number"),
            HandoverForm.Date => One(question, Days(said), "no-date"),
            HandoverForm.Dates => Set(question, Days(said)),
            HandoverForm.Quote => Quote(question, said),
            _ => Value(question, said),
        };
    }

    private static string[] Days(string said) => [.. Day().Matches(said).Select(m => m.Value).Distinct()];

    private static HandoverGrade Wrong(string mistake) => new(HandoverOutcome.Wrong, mistake);

    private static HandoverGrade One(HandoverQuestion question, string[] found, string none) => found switch
    {
        [] => new(HandoverOutcome.Invalid, none),
        [var only] when only == question.Gold[0] => new(HandoverOutcome.Right),
        [var only] => Wrong(question.Decoys.FirstOrDefault(d => d.Answer == only)?.Mistake ?? "other"),
        _ => Wrong(found.Contains(question.Gold[0]) ? "hedged" : "other"),
    };

    private static HandoverGrade Set(HandoverQuestion question, string[] found)
    {
        if (found.Length == 0) return new(HandoverOutcome.Invalid, "no-date");
        var gold = question.Gold.ToHashSet();
        if (gold.SetEquals(found)) return new(HandoverOutcome.Right);
        if (question.Decoys.FirstOrDefault(d => Days(d.Answer).ToHashSet().SetEquals(found)) is { } decoy) return Wrong(decoy.Mistake);
        return Wrong(gold.IsProperSupersetOf(found) ? "collapsed" : gold.IsProperSubsetOf(found) ? "extra" : "other");
    }

    private static HandoverGrade Value(HandoverQuestion question, string said)
    {
        var gold = question.Gold.Select(Plain).FirstOrDefault(g => Holds(said, g));
        var decoy = question.Decoys.FirstOrDefault(d => Holds(said, Plain(d.Answer)));
        if (gold is null) return Wrong(decoy?.Mistake ?? "other");
        if (decoy is not null) return Wrong("hedged");
        return said.Length <= gold.Length + Slack ? new(HandoverOutcome.Right) : new(HandoverOutcome.Invalid, "too-long");
    }

    private static HandoverGrade Quote(HandoverQuestion question, string said)
    {
        var gold = Plain(question.Gold[0]);
        if (question.Decoys.FirstOrDefault(d => said.Contains(Plain(d.Answer), StringComparison.Ordinal)) is { } decoy)
            return Wrong(decoy.Mistake);
        if (said.Contains(gold, StringComparison.Ordinal))
            return said.Length <= gold.Length + Slack ? new(HandoverOutcome.Right) : new(HandoverOutcome.Invalid, "too-long");
        // most of the words and not all of them: a quotation somebody improved
        var pairs = Pairs(gold);
        return Wrong(pairs.Count(Pairs(said).Contains) >= 0.6 * pairs.Count ? "altered" : "other");
    }

    private static HashSet<string> Pairs(string text) => [.. Enumerable.Range(0, Math.Max(0, text.Length - 1)).Select(i => text.Substring(i, 2))];

    /// <summary>Whether <paramref name="value"/> stands whole in <paramref name="said"/>: "print room" is not in "sprint room".</summary>
    private static bool Holds(string said, string value)
    {
        for (var at = said.IndexOf(value, StringComparison.Ordinal); at >= 0; at = said.IndexOf(value, at + 1, StringComparison.Ordinal))
            if ((at == 0 || !char.IsAsciiLetterOrDigit(said[at - 1]) || !char.IsAsciiLetterOrDigit(value[0])) &&
                (at + value.Length == said.Length || !char.IsAsciiLetterOrDigit(said[at + value.Length]) ||
                 !char.IsAsciiLetterOrDigit(value[^1]))) return true;
        return false;
    }

    /// <summary>One spelling of what means the same: width, case, quotation marks, spaces and the marks at either end.</summary>
    internal static string Plain(string text) =>
        Spaces().Replace(text.Normalize(NormalizationForm.FormKC).Replace('’', '\'').Replace('‘', '\'').Replace('“', '"').Replace('”', '"'), " ")
            .ToLowerInvariant().Trim(' ', '"', '\'', '`', '*', '.', ',', ';', ':', '!', '?', '。', '、', '「', '」', '『', '』', '(', ')');

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"\d+")] private static partial Regex Digits();
    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}")] private static partial Regex Day();
}

/// <summary>One graded answer.</summary>
internal sealed record HandoverRow(string Arm, string History, HandoverQuestion Question, HandoverGrade Grade)
{
    internal bool Right => Grade.Outcome == HandoverOutcome.Right;
    internal bool Wrong => Grade.Outcome == HandoverOutcome.Wrong;
}

/// <summary>What one reader did on every arm.</summary>
/// <param name="StandIn">A scripted reader, which checks the pipeline and can never carry a verdict.</param>
internal sealed record HandoverReader(string Name, string Vendor, string Model, bool StandIn, IReadOnlyList<HandoverRow> Rows)
{
    internal IReadOnlyList<HandoverRow> Arm(string arm) => [.. Rows.Where(r => r.Arm == arm && r.Question.Answerable)];
}

/// <summary>One arm against a cheaper one, on the same questions and the same reader.</summary>
internal sealed record HandoverComparison(string Arm, string Than, int Questions, int Gained, int Lost, int WrongMore, int HistoriesDown)
{
    internal double Gain => Questions == 0 ? 0 : (Gained - Lost) / (double)Questions;
    internal double P => BenchStats.McNemarExact(Lost, Gained);
    internal bool Clears => Gain >= HandoverBar.Gain && P < HandoverBar.P &&
        WrongMore * HandoverBar.WrongPrice <= Gained - Lost && HistoriesDown <= HandoverBar.HistoriesDown;
}

/// <summary>What was found about dreaming, by D398's rule.</summary>
internal sealed record HandoverDream(bool Meets, double Ratio, double Low, double High, double RightChange, IReadOnlyList<string> Missing);

/// <summary>The bar, written before any reader ran. Changing a number here after a run makes that run exploratory.</summary>
internal static class HandoverBar
{
    /// <summary>The least gain in right answers, as a share of the answerable questions.</summary>
    internal const double Gain = 0.10;
    internal const double P = 0.05;

    /// <summary>Right answers each additional wrong one must be paid for with.</summary>
    internal const int WrongPrice = 4;

    /// <summary>Histories in which the dearer arm may still do worse.</summary>
    internal const int HistoriesDown = 1;
    internal const int Vendors = 2;

    /// <summary>With nothing handed over a reader can get this share right before the questions themselves must be leaking.</summary>
    internal const double Leak = 0.05;
    internal const double Unreadable = 0.05;

    /// <summary>D398: the gain in right answers per unit of memory read, the drop in right answers allowed, and the dreams read.</summary>
    internal const double DreamGain = 0.15;
    internal const double DreamDrop = 0.02;
    internal const int Dreams = 3;

    /// <summary>Student's t, two-sided 95%, for six histories: the normal quantile would be too narrow.</summary>
    internal const double SixHistories = 2.570582;

    /// <summary>The same for as many histories as a comparison has.</summary>
    private static double Student(int histories) => histories switch
    {
        5 => 2.776445, 6 => SixHistories, _ => throw new ArgumentOutOfRangeException(nameof(histories), histories, "No quantile is written down for this many."),
    };

    internal static HandoverComparison Compare(HandoverReader reader, string arm, string than)
    {
        // only what both were asked: a set half answered can be looked at, and Unfit keeps it from carrying a verdict
        var pairs = reader.Arm(arm).Join(reader.Arm(than), r => r.Question.Id, r => r.Question.Id, (a, b) => (New: a, Old: b)).ToList();
        return new(arm, than, pairs.Count, pairs.Count(p => p.New.Right && !p.Old.Right), pairs.Count(p => !p.New.Right && p.Old.Right),
            Math.Max(0, pairs.Count(p => p.New.Wrong) - pairs.Count(p => p.Old.Wrong)),
            pairs.GroupBy(p => p.New.History).Count(g => g.Count(p => p.New.Right) < g.Count(p => p.Old.Right)));
    }

    /// <summary>Why a reader's answers cannot be read as a result, or null.</summary>
    internal static string? Unfit(HandoverReader reader, IReadOnlyList<string> arms, int answerable = HandoverCorpus.Answerable)
    {
        if (reader.StandIn) return "a stand-in, not a model";
        foreach (var arm in arms)
        {
            var rows = reader.Arm(arm);
            if (rows.Count != answerable) return $"'{arm}' has {rows.Count} of {answerable} questions";
            if (rows.Count(r => r.Grade.Outcome == HandoverOutcome.Invalid) > Unreadable * rows.Count) return $"too many unreadable answers for '{arm}'";
            if (arm == "none" && rows.Count(r => r.Right) > Leak * rows.Count) return "too many right with nothing handed over: the questions leak";
        }
        return null;
    }

    /// <summary>The hand-over to recommend: start at the cheapest, and move to a dearer arm only where it clears the bar for every
    /// vendor. Null, with the reason, where the readers cannot carry one.</summary>
    /// <param name="arms">Cheapest first.</param>
    internal static (string? Arm, string Why) Recommend(IReadOnlyList<HandoverReader> readers, IReadOnlyList<string> arms,
        int answerable = HandoverCorpus.Answerable)
    {
        var fit = readers.Where(r => Unfit(r, arms, answerable) is null).ToList();
        var vendors = fit.Select(r => r.Vendor.Trim().ToLowerInvariant()).Distinct().Count();
        if (vendors < Vendors) return (null, $"needs complete answers from {Vendors} vendors, has {vendors}");
        var held = arms[0];
        foreach (var arm in arms.Skip(1))
            if (fit.All(r => Compare(r, arm, held).Clears)) held = arm;
        return (held, held == arms[0]
            ? $"nothing dearer cleared the bar against '{held}' for all {fit.Count} readers, so no hand-over has earned a recommendation"
            : $"the cheapest of {arms.Count} arms no dearer one beat for all {fit.Count} readers");
    }

    /// <summary>D398's rule for one reader: <paramref name="size"/> is the memory handed, by arm and history, in
    /// <paramref name="unit"/>, and <paramref name="basis"/> the arm that read the originals.</summary>
    internal static HandoverDream Dream(HandoverReader reader, IReadOnlyList<string> dreams, Func<string, string, double> size,
        string basis = "both", int among = 6, string unit = "characters of memory")
    {
        var histories = reader.Arm(basis).Select(r => r.History).Distinct().ToList();
        double Rights(string arm, string history) => reader.Arm(arm).Count(r => r.History == history && r.Right);
        // nothing right costs nothing to divide: a reader may answer a whole history unread
        double Density(string arm, string history) => Rights(arm, history) is > 0 and var right ? right / size(arm, history) * 1000 : 0;
        var missing = new List<string>();
        if (reader.StandIn) missing.Add("a stand-in, not a model");
        if (dreams.Count < Dreams) missing.Add($"{Dreams} separate dreams, has {dreams.Count}");
        if (histories.Count != among) missing.Add($"answers on {among} histories");
        if (dreams.Count == 0 || histories.Count == 0) return new(false, 0, 0, 0, 0, missing);

        var differences = histories.Select(h => dreams.Average(d => Density(d, h)) - Density(basis, h)).ToList();
        var usual = histories.Average(h => Density(basis, h));
        var (mean, low, high) = BenchStats.PairedMeanInterval(differences, Student(among));
        var ratio = usual == 0 ? 0 : mean / usual;
        var change = (dreams.Average(d => reader.Arm(d).Count(r => r.Right)) - reader.Arm(basis).Count(r => r.Right)) / reader.Arm(basis).Count;
        if (ratio < DreamGain) missing.Add($"{DreamGain:P0} more right answers per 1,000 {unit}");
        if (low <= 0) missing.Add("an interval above zero");
        if (change < -DreamDrop) missing.Add($"no more than {DreamDrop:P0} fewer right answers");
        return new(missing.Count == 0, ratio, low, high, change, missing);
    }
}
