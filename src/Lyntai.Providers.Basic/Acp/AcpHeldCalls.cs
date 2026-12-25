using System.Text.Json;
using Lyntai.Agents;
using Lyntai.Providers.Basic;
using Lyntai.Text;

namespace Lyntai.Providers.Acp;

/// <summary>The calls of one turn an agent opened before it had written their arguments, each kept back until they are whole, so a
/// call is still ONE <see cref="ToolCall"/> and that one says what it does. claude-agent-acp opens a call with
/// <c>rawInput: {}</c> as the model names the tool and sends the arguments in updates that state no status.
/// <para><b>What says a call is whole</b> is the agent's, and no clock's: the call's own progress (a status past
/// <c>pending</c>, a tool response, a permission request that names it), a <c>usage_update</c> or the next call beside it once
/// some arguments have come, or the end of the turn. Another call's result or a subagent's frame says nothing of it.</para></summary>
internal sealed class AcpHeldCalls
{
    // what describes a call; content is the agent's preview of it until the call is under way, and its output after
    private static readonly string[] Describing = ["title", "kind", "rawInput", "locations"];

    private readonly List<Held> _held = [];

    /// <summary>Whether a <c>tool_call</c> is one to hold: not begun, and its <c>rawInput</c> stated empty. An agent that states no
    /// <c>rawInput</c> at all has said nothing is coming.</summary>
    public static bool IsUnwritten(JsonElement call) =>
        !IsUnderWay(call) && call.TryGetProperty("rawInput", out var input) && IsBlank(input);

    /// <summary>Whether a call's own frame says it has begun or finished.</summary>
    public static bool IsUnderWay(JsonElement update) =>
        WireJson.String(update, "status") is not (null or "pending")
        || (WireJson.Object(update, "_meta") is { } meta && WireJson.Object(meta, "claudeCode") is { } claude && claude.TryGetProperty("toolResponse", out _));

    public void Hold(string id, JsonElement call, string? parent)
    {
        var held = new Held(id, parent);
        foreach (var member in call.EnumerateObject()) held.Set(member.Name, member.Value);
        _held.Add(held);
    }

    /// <summary>Lay what a later frame of the call says over what is held; no-op for a call that is not.</summary>
    public void Write(string id, JsonElement update)
    {
        if (_held.Find(h => h.Id == id) is not { } held) return;
        foreach (var name in Describing)
        {
            if (update.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null && !(name == "rawInput" && IsBlank(value)))
                held.Set(name, value);
        }

        if (!IsUnderWay(update) && update.TryGetProperty("content", out var preview)) held.Set("content", preview);
    }

    /// <summary>The call itself, held no longer; null when it is not held.</summary>
    public ToolCall? Take(string id)
    {
        if (_held.Find(h => h.Id == id) is not { } held) return null;
        _held.Remove(held);
        return held.Call();
    }

    /// <summary>Every call that has some arguments, in the order they were opened.</summary>
    public IReadOnlyList<ToolCall> TakeWritten() => Take(static h => h.Written);

    /// <summary>The same for the calls of one <paramref name="parent"/> (null: the session's own).</summary>
    public IReadOnlyList<ToolCall> TakeWritten(string? parent) => Take(h => h.Written && h.Parent == parent);

    /// <summary>Every call held, whatever has come of it: nothing more will.</summary>
    public IReadOnlyList<ToolCall> TakeAll() => Take(static _ => true);

    private IReadOnlyList<ToolCall> Take(Predicate<Held> which)
    {
        if (_held.Count == 0) return [];
        var taken = _held.FindAll(which);
        _held.RemoveAll(which);
        return [.. taken.Select(h => h.Call())];
    }

    private static bool IsBlank(JsonElement input) => input.ValueKind == JsonValueKind.Object && !input.EnumerateObject().Any();

    private sealed class Held(string id, string? parent)
    {
        // each member's own text, so the payload keeps the agent's spelling and outlives the line it was read from
        private readonly List<(string Name, string Raw)> _members = [];
        private string? _kind;
        private string? _title;

        public string Id => id;

        public string? Parent => parent;

        public bool Written { get; private set; }

        public void Set(string name, JsonElement value)
        {
            var at = _members.FindIndex(m => m.Name == name);
            if (at < 0) _members.Add((name, value.GetRawText()));
            else _members[at] = (name, value.GetRawText());
            if (name == "kind") _kind = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            if (name == "title") _title = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            if (name == "rawInput") Written = !IsBlank(value);
        }

        public ToolCall Call()
        {
            var payload = JsonExtract.WriteObject(writer =>
            {
                foreach (var (name, raw) in _members)
                {
                    writer.WritePropertyName(name);
                    // already parsed once, and the writer's own check would refuse nesting past 64
                    writer.WriteRawValue(raw, skipInputValidation: true);
                }
            });
            return new ToolCall(_kind ?? _title ?? "tool", payload, id) { ParentCallId = parent };
        }
    }
}
