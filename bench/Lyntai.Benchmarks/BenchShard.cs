using System.Globalization;

namespace Lyntai.Benchmarks;

/// <summary>One part of a run split into parts, asked for by <c>--shard 2/3</c>: the second of three. The parts share no
/// unit and together hold every unit, so they may run in any order or side by side, and
/// <c>node devtools/dev.mjs bench-compare a-1,a-2,a-3 b-1,b-2,b-3</c> joins them, refusing a side with a part missing.
/// <para>A bench splits on a unit whose result no other unit touches: a conversation in <c>memory-locomo</c>, a seed in
/// <c>memory-sweep</c>. The sample is drawn before the split, so a split run asks the questions the whole one would.</para></summary>
/// <param name="Index">Which part, from 1.</param>
/// <param name="Of">How many parts the run was split into.</param>
internal sealed record BenchShard(int Index, int Of)
{
    /// <summary>The flag that asks for one part.</summary>
    internal const string Flag = "--shard";

    /// <summary>The part as recorded, <c>index/of</c>.</summary>
    internal string Spec => $"{Index}/{Of}";

    /// <summary>Whether the unit at <paramref name="position"/>, counted from 0 over the whole run, is in this part.</summary>
    internal bool Holds(int position) => position % Of == Index - 1;

    /// <summary>The part the arguments ask for, or null when they ask for the whole run.</summary>
    /// <exception cref="ArgumentException">The flag names no part, or appears twice.</exception>
    internal static BenchShard? Parse(IReadOnlyList<string> args)
    {
        var at = Enumerable.Range(0, args.Count).Where(i => args[i] == Flag).ToList();
        if (at.Count == 0) return null;

        var asked = at[0] + 1 < args.Count ? args[at[0] + 1] : "";
        if (at.Count == 1 && asked.Split('/') is [var part, var whole]
            && int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
            && int.TryParse(whole, NumberStyles.None, CultureInfo.InvariantCulture, out var of) && index >= 1 && index <= of)
            return new BenchShard(index, of);

        throw new ArgumentException($"{Flag} '{asked}' is not one part of a whole, such as 2/3, asked for once.");
    }
}
