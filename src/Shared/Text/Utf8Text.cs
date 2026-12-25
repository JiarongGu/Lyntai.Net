using System.Diagnostics.CodeAnalysis;
using System.Text;
using Lyntai.Cortex;
using Lyntai.Jobs;

namespace Lyntai.Storage;

/// <summary>
/// Text as every backend stores it. A lone surrogate (a reply cut inside a pair carries one) has no UTF-8 spelling,
/// and Postgres refuses U+0000 in text, so each store replaces either with U+FFFD, at the write and on the lookup,
/// and a key written with one is found by the same key (<c>docs/DECISIONS.md</c> D262). Linked into Core, for its vector
/// store, and into the in-process, file and SQL stores.
/// </summary>
internal static class Utf8Text
{
    /// <summary>The text with each lone surrogate and each U+0000 replaced by U+FFFD, or the same instance when it
    /// holds neither.</summary>
    [return: NotNullIfNotNull(nameof(text))]
    public static string? Scrub(string? text) => Replace(text, nul: true);

    /// <summary>A search query with each lone surrogate replaced by U+FFFD but each U+0000 KEPT: <c>SearchTerms</c>
    /// splits a query at a NUL as at whitespace (D326), which a U+FFFD would not.</summary>
    [return: NotNullIfNotNull(nameof(query))]
    public static string? ScrubQuery(string? query) => Replace(query, nul: false);

    private static string? Replace(string? text, bool nul)
    {
        if (text is null) return null;
        var span = text.AsSpan();
        if (span.IndexOfAnyInRange('\uD800', '\uDFFF') < 0 && !(nul && span.Contains('\0'))) return text;
        var scrubbed = new StringBuilder(text.Length);
        while (!span.IsEmpty)
        {
            // an unpaired surrogate decodes as the replacement rune, having consumed its one char
            Rune.DecodeFromUtf16(span, out var rune, out var consumed);
            scrubbed.Append(nul && rune.Value == 0 ? Rune.ReplacementChar.ToString() : rune.ToString());
            span = span[consumed..];
        }
        return scrubbed.ToString();
    }

    /// <summary><see cref="Scrub(string?)"/> over a map's keys and values; null stays null, and a map with nothing to
    /// replace is returned as it is.</summary>
    [return: NotNullIfNotNull(nameof(map))]
    public static IReadOnlyDictionary<string, string>? Scrub(IReadOnlyDictionary<string, string>? map) =>
        map is null || !map.Any(p => Scrub(p.Key) != p.Key || Scrub(p.Value) != p.Value)
            ? map
            : map.GroupBy(p => Scrub(p.Key)!, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => Scrub(g.Last().Value)!, StringComparer.Ordinal);

    /// <summary>Each id scrubbed; null stays null.</summary>
    [return: NotNullIfNotNull(nameof(ids))]
    public static string[]? Scrub(IReadOnlyCollection<string>? ids) => ids is null ? null : [.. ids.Select(id => Scrub(id)!)];

    // The records several backends store whole: the fields that are text are named once here, not once per store.

    /// <summary>The spec with its lane, type, payload and partition key scrubbed.</summary>
    public static JobSpec Scrub(JobSpec spec) => spec with
    {
        Lane = Scrub(spec.Lane), Type = Scrub(spec.Type), Payload = Scrub(spec.Payload), PartitionKey = Scrub(spec.PartitionKey),
    };

    /// <summary>The message with its text, code and arguments scrubbed; null stays null.</summary>
    [return: NotNullIfNotNull(nameof(message))]
    public static JobMessage? Scrub(JobMessage? message) => message is null ? null : message with
    {
        Text = Scrub(message.Text), Code = Scrub(message.Code), Arguments = Scrub(message.Arguments),
    };

    /// <summary>The result with its scorer, group and reason scrubbed.</summary>
    public static ScoredResult Scrub(ScoredResult result) => result with
    {
        ScorerId = Scrub(result.ScorerId), ScorerName = Scrub(result.ScorerName), Group = Scrub(result.Group),
        Reason = Scrub(result.Reason),
    };

    /// <summary>The trace with its session, mode, trace id and every step's kind, label and detail scrubbed.</summary>
    public static RunTrace Scrub(RunTrace trace) => trace with
    {
        SessionId = Scrub(trace.SessionId), Mode = Scrub(trace.Mode), TraceId = Scrub(trace.TraceId),
        Steps = [.. trace.Steps.Select(s => s with { Kind = Scrub(s.Kind), Label = Scrub(s.Label), Detail = Scrub(s.Detail) })],
    };
}
