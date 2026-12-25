using System.Globalization;
using Lyntai.Memory.Linking;

namespace Lyntai.Benchmarks;

/// <summary>One default-off option of the memory read, turned on for a whole run by <c>--with name=value</c>, so the run
/// without the flag is its pair and <c>node devtools/dev.mjs bench-compare</c> reads the two (<c>TASKS.md</c> Part 538).
/// One at a time: a run with two on cannot say which one moved anything.
/// <para>A walk's kind shares and walked-edge strengthening are not here. They act on a walk through a lens, which
/// <see cref="MemoryDivergentBench"/> measures off and on in one run.</para></summary>
/// <param name="Spec">The option as recorded, <c>name=value</c>.</param>
/// <param name="HubCorrection"><see cref="Lyntai.Memory.Seeding.SemanticSeedOptions.HubCorrection"/> (D396).</param>
/// <param name="HubLimit">The bench's own <see cref="Benchmarks.HubLimit"/> over the similarity links (D421).</param>
internal sealed record ReadOption(string Spec, int? HubCorrection = null, HubLimit? HubLimit = null)
{
    private const string Choices = "hub-correction=<k>, mutual-nearest=<k> or max-incoming=<edges>";

    /// <summary>The option the arguments turn on, or null when they turn on none.</summary>
    /// <exception cref="ArgumentException">The flag names no option, a value below one, or appears twice.</exception>
    internal static ReadOption? Parse(IReadOnlyList<string> args)
    {
        var at = Enumerable.Range(0, args.Count).Where(i => args[i] == BenchResults.OptionFlag).ToList();
        if (at.Count == 0) return null;
        if (at.Count > 1) throw new ArgumentException($"{BenchResults.OptionFlag} takes one option a run, or neither could be credited.");

        var asked = at[0] + 1 < args.Count ? args[at[0] + 1] : "";
        var split = asked.IndexOf('=');
        if (split < 0 || !int.TryParse(asked[(split + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value < 1)
            throw new ArgumentException($"{BenchResults.OptionFlag} '{asked}' is not {Choices}, each at least 1.");

        var spec = $"{asked[..split]}={value}";
        return asked[..split] switch
        {
            "hub-correction" => new ReadOption(spec, HubCorrection: value),
            "mutual-nearest" => new ReadOption(spec, HubLimit: HubLimit.MutualNearest(value)),
            "max-incoming" => new ReadOption(spec, HubLimit: HubLimit.MaxIncoming(value)),
            _ => throw new ArgumentException($"{BenchResults.OptionFlag} '{asked}' is not {Choices}."),
        };
    }

    /// <summary>The graph engine's own default linking set with its similarity links under <paramref name="limit"/>. The seam
    /// takes a whole set, so an arm that restated part of it would differ from the default by more than the limit.</summary>
    internal static IReadOnlyList<IMemoryLinkingPolicy> DefaultLinking(HubLimit? limit) =>
    [
        limit is null ? new SimilarityLinkingPolicy() : new HubLimitedLinking(limit), new SubjectLinkingPolicy(),
        new SequenceLinkingPolicy(), new ThreadLinkingPolicy(),
    ];
}
