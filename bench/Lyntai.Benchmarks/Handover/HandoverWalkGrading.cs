using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lyntai.Benchmarks;

/// <summary>What one walk's answer came to.</summary>
/// <param name="Grade"><see cref="HandoverOutcome.Right"/> only where the entries it names show the answer.</param>
/// <param name="Reached">Everything the answer needs was shown during the walk, whatever the reader made of it.</param>
/// <param name="Misled">It was not, and an entry that looks as if it settled the question was.</param>
/// <param name="Refined">The support counts an entry a dream condensed.</param>
internal sealed record HandoverWalkGrade(HandoverGrade Grade, bool Reached, bool Misled, bool Refined);

/// <summary>Grades a walk by rule: the answer as <see cref="HandoverGrading"/> grades any, then the entries it is said to rest on.</summary>
internal static partial class HandoverWalkGrading
{
    /// <summary>Entries named beside those that show the answer before naming them stops meaning anything.</summary>
    internal const int Extra = 2;

    /// <summary>The answer and the numbers it rests on. The object may sit among other text; of several the last is the answer.</summary>
    internal static (string? Answer, IReadOnlyList<int> From) Read(string reply)
    {
        (string?, IReadOnlyList<int>) read = (null, []);
        var bytes = Encoding.UTF8.GetBytes(reply);
        for (var at = Array.IndexOf(bytes, (byte)'{'); at >= 0; at = Array.IndexOf(bytes, (byte)'{', at + 1))
        {
            try
            {
                var reader = new Utf8JsonReader(bytes.AsSpan(at), isFinalBlock: true, default);
                if (!JsonDocument.TryParseValue(ref reader, out var doc)) continue;
                using (doc)
                    if (doc.RootElement.TryGetProperty("answer", out var answer))
                        read = (HandoverGrading.Say(answer), doc.RootElement.TryGetProperty("from", out var from)
                            ? [.. Number().Matches(from.GetRawText()).Select(m => int.Parse(m.Value, CultureInfo.InvariantCulture)).Distinct()] : []);
            }
            catch (JsonException) { /* not an object that starts here */ }
        }
        return read;
    }

    internal static HandoverWalkGrade Grade(HandoverWalkQuestion question, HandoverWalkRecord walk)
    {
        var (answer, from) = Read(walk.Reply);
        var grade = HandoverGrading.Grade(question.Ask, answer);
        var shown = walk.Lines.SelectMany(l => l.Ids).ToHashSet();
        var reached = question.Shown.Any(shown.IsSupersetOf);
        var (missing, refined) = Support(question, walk, from);
        if (grade.Outcome == HandoverOutcome.Right && missing is not null) grade = new(HandoverOutcome.Unsupported, missing);
        return new(grade, reached, !reached && question.Ask.Traps.Concat(question.Shown.SelectMany(s => s)).Any(shown.Contains),
            refined && grade.Outcome == HandoverOutcome.Right);
    }

    /// <summary>What the entries named lack, or null where they show the answer.</summary>
    private static (string? Missing, bool Refined) Support(HandoverWalkQuestion question, HandoverWalkRecord walk, IReadOnlyList<int> from)
    {
        if (from.Count == 0) return ("nothing-named", false);
        if (from.Any(n => walk.Lines.All(l => l.Number != n))) return ("never-shown", false);
        var named = walk.Lines.Where(l => from.Contains(l.Number)).ToList();
        var ids = named.SelectMany(l => l.Ids).ToHashSet();
        if (question.Shown.Where(ids.IsSupersetOf).ToList() is not [_, ..] whole)
            return (question.Shown.Any(s => s.Any(ids.Contains)) ? "part-of-it" : "other-entries", false);
        return whole.All(s => named.Count(l => !l.Ids.Any(s.Contains)) > Extra)
            ? ("everything-named", false)
            : (null, whole.All(s => !named.Where(l => !l.Refined).SelectMany(l => l.Ids).ToHashSet().IsSupersetOf(s)));
    }

    [GeneratedRegex(@"\d+")] private static partial Regex Number();
}

/// <summary>What a walk's reads cost in tokens. Every call sends again what was read before it, so a long walk pays for its first read many
/// times, and that is what is counted.</summary>
internal static class HandoverTokens
{
    /// <summary>Whether a maker's input figure holds the whole prompt. The one-shot claude CLI reports what it wrote to its cache apart, and
    /// <see cref="Inference.TextUsage"/> has no place for it, so its input is a part and is never passed off as the whole. That codex counts what it read from its cache inside its input is its
    /// maker's convention and no recording here shows it, so <see cref="Reported"/> refuses a walk whose figures contradict it.</summary>
    internal static bool WholeInput(string provider) => provider is "llama" or "codex-cli";

    /// <summary>As the maker counted: how much larger each later call's input was than the first, which held the question alone. Null where it
    /// did not say, or said something that cannot be.</summary>
    internal static long? Reported(HandoverWalkRecord walk, bool wholeInput)
    {
        var later = walk.Calls.Where(c => c.Carried > 0).ToList();
        if (later.Count == 0) return 0;
        if (!wholeInput || walk.Calls.Any(c => c.CacheRead > c.Input) || walk.Calls[0] is not { Carried: 0, Input: { } alone } || later.Any(c => c.Input is null || c.Input <= alone)) return null;
        return later.Sum(c => c.Input!.Value - alone);
    }

    /// <summary>As one named tokenizer counts the words the reads told: a true count in that vocabulary, and nobody's bill.</summary>
    internal static long Counted(HandoverWalkRecord walk, Func<string, int> count)
    {
        var each = walk.Steps.Select(s => (long)count(s.Told)).ToList();
        return walk.Calls.Sum(c => each.Take(c.Carried).Sum());
    }

    /// <summary>One counter for every walk of a comparison: the maker's where it has a figure for all of them, else the tokenizer's, else none.</summary>
    internal static (Func<HandoverWalkRecord, long>? Of, string By) Choose(IReadOnlyList<HandoverWalkRecord> walks, bool wholeInput, Func<string, int>? count, string? tokenizer)
    {
        if (walks.All(w => Reported(w, wholeInput) is not null)) return (w => Reported(w, wholeInput)!.Value, "as its maker reported");
        return count is null ? (null, "unknown") : (w => Counted(w, count), $"as {tokenizer} counts, not as billed");
    }
}

/// <summary>The walk's bar, written before any reader took one. It is <see cref="HandoverBar"/>'s, over right answers whose entries show them,
/// and what it decides is written here too: where <see cref="HandoverWalk.Free"/> clears it over <see cref="HandoverWalk.Lookup"/> for every
/// vendor, the guides tell a host to give a newcomer all three reads; where it does not, lookup alone is what they name. A dream is held to
/// D398's rule against the same walk over the originals, per memory token.</summary>
internal static class HandoverWalkBar
{
    internal static (string? Arm, string Why) Recommend(IReadOnlyList<HandoverReader> readers, int answerable) =>
        HandoverBar.Recommend(readers, HandoverWalk.Arms, answerable);

    /// <param name="tokens">The memory tokens a matter's walks took on an arm, or null where nobody can say.</param>
    internal static HandoverDream Dream(HandoverReader reader, IReadOnlyList<string> dreams, Func<string, string, double>? tokens, int matters)
    {
        if (tokens is null) return new(false, 0, 0, 0, 0, ["a count of memory tokens (name one with --tokenizer)"]);
        return HandoverBar.Dream(reader, dreams, tokens, HandoverWalk.Free, matters, "memory tokens");
    }
}
