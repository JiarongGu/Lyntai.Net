using System.Text.Json;
using Lyntai.Inference;
using Lyntai.Providers.Basic;

namespace Lyntai.Providers.ClaudeCli;

/// <summary>Shared field-extraction for the <c>claude --output-format stream-json</c> wire format, so the
/// two readers of it (<see cref="StreamJsonParser"/> — provider events; <see cref="StreamJsonAgentReader"/>
/// — agent-session events) can't drift on how a usage number or a text-block array is read.</summary>
internal static class StreamJsonFields
{
    /// <summary>Read the <c>usage</c> object of a terminal <c>result</c> line, or of an assistant line's
    /// <c>message</c>, and the <c>total_cost_usd</c> beside it (a result line's alone); null when there is no usage
    /// object.</summary>
    /// <param name="parent">The object holding <c>usage</c>.</param>
    public static WireUsage? ReadUsage(JsonElement parent) =>
        WireJson.Object(parent, "usage") is { } usage
            ? new WireUsage(
                WireJson.Int64(usage, "input_tokens"),
                WireJson.Int64(usage, "output_tokens"),
                WireJson.Int64(usage, "cache_read_input_tokens"),
                WireJson.Int64(usage, "cache_creation_input_tokens"),
                WireJson.Finite(parent, "total_cost_usd"))
            : null;

    /// <summary>The <c>total_cost_usd</c> of a <c>result</c> line, to the digit the CLI wrote; null when it states none that can be
    /// read. It is stated beside the usage and not inside it, so it is read whether or not there is any.</summary>
    /// <param name="result">The <c>result</c> line.</param>
    public static decimal? ReadCost(JsonElement result) =>
        result.TryGetProperty("total_cost_usd", out var cost) && cost.ValueKind == JsonValueKind.Number && cost.TryGetDecimal(out var amount) && amount >= 0
            ? amount
            : null;

    /// <summary>Whether a terminal <c>result</c> line reports a failed turn: <c>is_error: true</c>, or a <c>subtype</c>
    /// beginning with <c>error</c> (<c>error_max_turns</c>, <c>error_during_execution</c>) whatever <c>is_error</c>
    /// says. <c>is_error: true</c> leads, so a <c>success</c> subtype beside it is still a failure — a rejected key has
    /// been recorded with exactly that pair — and any other subtype, unknown ones included, is an answer.</summary>
    public static bool IsFailedResult(JsonElement root) =>
        (root.TryGetProperty("is_error", out var isError) && isError.ValueKind == JsonValueKind.True)
        || WireJson.String(root, "subtype") is { } subtype && subtype.StartsWith("error", StringComparison.Ordinal);

    /// <summary>Concatenate the text of every <c>{"type":"text","text":…}</c> block in a content array
    /// (Anthropic message content is an array of typed blocks). Empty for a non-array / no text blocks; a
    /// block that is not an object is skipped.</summary>
    public static string ConcatTextBlocks(JsonElement content)
    {
        if (content.ValueKind != JsonValueKind.Array) return "";
        return string.Concat(content.EnumerateArray()
            .Where(b => WireJson.String(b, "type") == "text")
            .Select(b => WireJson.String(b, "text") ?? ""));
    }
}
