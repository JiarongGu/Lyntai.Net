using System.Globalization;

namespace Lyntai.Tests.Memory.Corpus;

/// <summary>What an arm's store held when it was read, in counts.</summary>
/// <param name="Edges">Edges by kind.</param>
/// <param name="Weights">Their summed weight, by kind.</param>
/// <param name="Taught">Entries whose standing the history before the read changed; 0 without one.</param>
/// <param name="Untouched">Whether the measured walks left every entry and edge as they found it.</param>
public sealed record DivergentStore(IReadOnlyDictionary<string, int> Edges, IReadOnlyDictionary<string, double> Weights, int Taught,
    bool Untouched);

/// <summary>Whether an arm was SEEN doing the one thing it is named for. An option that never acted scores the same as one that
/// does nothing, and only the second is a result. Each check answers null when it holds, else why the numbers do not measure
/// the option.</summary>
public static class DivergentClaims
{
    private const string Resembles = "resembles";

    /// <summary>Reading the store changed nothing in it, so the order of the questions is no factor.</summary>
    public static string? LeftAlone(DivergentArm arm) =>
        arm.Store?.Untouched == false ? $"reading `{arm.Name}` changed its store, so later questions met another one" : null;

    /// <summary>The walk left the first page, and never by resemblance.</summary>
    public static string? Wanders(DivergentArm arm) =>
        Reached(arm, Resembles) is > 0 and var near ? $"`{arm.Name}` reached {near} entries by resemblance, which `wander` does not walk"
        : Total(arm) == 0 ? $"`{arm.Name}` reached nothing past its first page" : null;

    /// <summary>The walk did go by resemblance.</summary>
    public static string? WalksResemblance(DivergentArm arm) =>
        Reached(arm, Resembles) == 0 ? $"`{arm.Name}` reached nothing by resemblance, so limiting those links could not show" : null;

    /// <summary>An option that acts on the recall changed at least one first page.</summary>
    public static string? MovesFirstPages(DivergentArm off, DivergentArm on) =>
        Pairs(off, on).Any(p => !p.Off.Path![0].SequenceEqual(p.On.Path![0])) ? null
            : $"`{on.Name}` returned every first page of `{off.Name}` unchanged, so the option never re-ranked one";

    /// <summary>No walk holds more of a kind than its cap, and without the caps at least one did.</summary>
    public static string? Caps(DivergentArm off, DivergentArm on, IReadOnlyDictionary<string, int> caps)
    {
        bool Over(DivergentReading r) => caps.Any(c => r.Along?.GetValueOrDefault(c.Key) > c.Value);
        return on.Readings.Any(Over) ? $"`{on.Name}` holds more of a kind than its share allows"
            : !off.Readings.Any(Over) ? $"no walk of `{off.Name}` held more of a kind than the shares allow, so they never applied" : null;
    }

    /// <summary>The store holds fewer resemblance links, some still, and exactly as many of every other kind.</summary>
    public static string? LinksLess(DivergentArm off, DivergentArm on)
    {
        if (off.Store is not { } all || on.Store is not { } fewer) return "a store was not counted";
        var (before, after) = (all.Edges.GetValueOrDefault(Resembles), fewer.Edges.GetValueOrDefault(Resembles));
        if (after >= before) return $"the limit refused no link: {before} by resemblance without it, {after} with it";
        if (after == 0) return "the limit refused every resemblance link, which is another arm: a store without the kind";
        return SameBut(all, fewer, Resembles) is { } kind ? $"the stores also differ in `{kind}` links, so there are two differences" : null;
    }

    /// <summary>A history taught the store something before the read.</summary>
    public static string? Taught(DivergentArm arm) => arm.Store?.Taught > 0 ? null : $"the history of `{arm.Name}` taught its store nothing";

    /// <summary>The store holds the same edges, and some weigh more.</summary>
    public static string? Strengthens(DivergentArm off, DivergentArm on)
    {
        if (off.Store is not { } plain || on.Store is not { } heavier) return "a store was not counted";
        if (SameBut(plain, heavier, null) is { } kind) return $"the stores differ in how many `{kind}` links they hold, so weight is not the one difference";
        var (before, after) = (plain.Weights.Values.Sum(), heavier.Weights.Values.Sum());
        return after > before ? null
            : string.Create(CultureInfo.InvariantCulture, $"no walked edge was strengthened: the links weigh {before:F0} without it and {after:F0} with it");
    }

    private static string? SameBut(DivergentStore a, DivergentStore b, string? but) =>
        a.Edges.Keys.Union(b.Edges.Keys).FirstOrDefault(k => k != but && a.Edges.GetValueOrDefault(k) != b.Edges.GetValueOrDefault(k));

    private static int Reached(DivergentArm arm, string kind) => arm.Readings.Sum(r => r.Along?.GetValueOrDefault(kind) ?? 0);

    private static int Total(DivergentArm arm) => arm.Readings.Sum(r => r.Reached);

    /// <summary>The questions both arms kept a walk for.</summary>
    internal static IReadOnlyList<(DivergentReading Off, DivergentReading On)> Pairs(DivergentArm off, DivergentArm on)
    {
        var before = off.Readings.Where(r => r.Path is not null).ToDictionary(r => r.Question, StringComparer.Ordinal);
        return [.. on.Readings.Where(r => r.Path is not null && before.ContainsKey(r.Question)).Select(r => (before[r.Question], r))];
    }

    /// <summary>How many walks differ in any entry or its order; null when neither run kept them.</summary>
    internal static int? Changed(DivergentArm off, DivergentArm on) => Pairs(off, on) is { Count: > 0 } pairs
        ? pairs.Count(p => p.Off.Path!.Count != p.On.Path!.Count || p.Off.Path.Zip(p.On.Path).Any(s => !s.First.SequenceEqual(s.Second)))
        : null;
}
