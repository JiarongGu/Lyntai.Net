using System.Text.Json;
using Lyntai.Providers.Basic;

namespace Lyntai.Providers.Acp;

/// <summary>One option of a session, as an agent's <c>configOptions</c> list states it. Read without trusting the shape: an entry
/// with no id is no option.</summary>
/// <param name="Id">What <c>session/set_config_option</c> names it by.</param>
/// <param name="Category">The protocol's word for what it sets, which it may leave out.</param>
/// <param name="Current">The value it is set to now, or null when the agent stated none.</param>
/// <param name="Offered">Every value it may be set to, grouped choices flattened, in the agent's order.</param>
/// <param name="IsChoice">Whether it is a choice among values, which is the only kind a turn sets.</param>
internal sealed record AcpModelOption(string Id, string? Category, string? Current, IReadOnlyList<string> Offered, bool IsChoice)
{
    public const string ModelCategory = "model";

    public const string ModeCategory = "mode";

    /// <summary>The category the protocol gives an option that sets how hard the agent thinks, which is what a turn's
    /// effort is carried through.</summary>
    public const string EffortCategory = "thought_level";

    /// <summary>The options <paramref name="holder"/> lists — a <c>session/new</c>, <c>load</c> or <c>resume</c> answer, a
    /// <c>session/set_config_option</c> answer, or a <c>config_option_update</c> — or null when it lists none at all.</summary>
    public static IReadOnlyList<AcpModelOption>? ReadAll(JsonElement holder)
    {
        if (WireJson.Array(holder, "configOptions") is not { } list) return null;
        var options = new List<AcpModelOption>();
        foreach (var option in list.EnumerateArray())
        {
            if (WireJson.String(option, "id") is not { Length: > 0 } id) continue;
            var choices = WireJson.Array(option, "options");
            options.Add(new AcpModelOption(id, WireJson.String(option, "category"), WireJson.String(option, "currentValue"),
                choices is { } values ? [.. Values(values)] : [], choices is not null));
        }
        return options;
    }

    /// <summary>The option that sets <paramref name="category"/>: the one that states the category, else one that states none and
    /// carries the id agents give it, since the protocol lets an agent leave the category out. An option of another category is
    /// never taken for its id.</summary>
    public static AcpModelOption? Find(IReadOnlyList<AcpModelOption> options, string category) =>
        options.FirstOrDefault(o => o.IsChoice && o.Category == category)
        ?? options.FirstOrDefault(o => o.IsChoice && o.Category is null && UsualId(o.Id, category));

    public bool Same(AcpModelOption other) =>
        Id == other.Id && Category == other.Category && Current == other.Current && IsChoice == other.IsChoice && Offered.SequenceEqual(other.Offered);

    private static bool UsualId(string id, string category) =>
        id == category || category == EffortCategory && id is "reasoning_effort" or "effort";

    private static IEnumerable<string> Values(JsonElement choices)
    {
        foreach (var choice in choices.EnumerateArray())
        {
            if (choice.ValueKind != JsonValueKind.Object) continue;
            if (WireJson.String(choice, "value") is { } value) yield return value;
            else if (WireJson.Array(choice, "options") is { } group)
                foreach (var inner in Values(group)) yield return inner;
        }
    }
}
