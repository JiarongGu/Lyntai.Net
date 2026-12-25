using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lyntai.Agents;

namespace Lyntai.EmbeddedAssistant;

/// <summary>The two tools a model has for the desk itself: find something on it, and say that the person took something back.</summary>
public static class DeskTools
{
    /// <summary>Reads; changes nothing.</summary>
    public const string Find = "desk_find";

    /// <summary>Takes an item, or some words of one, off the desk; put it to the person first.</summary>
    public const string TakenBack = "desk_taken_back";

    internal static ITool FindTool(Desk desk) => new FunctionTool(Find, async (arguments, ct) =>
        {
            var turn = Turn.Current;
            var found = await desk.FindAsync(turn.Desk, Read(arguments, "words"), limit: 6, passage: 1200, ct).ConfigureAwait(false);
            var answer = new StringBuilder();
            foreach (var (item, passage) in found)
            {
                turn.Shown.TryAdd(item.Id, item);
                answer.Append($"[{item.Id}] {item.Title ?? item.By + " said"}: {passage}\n");
            }
            return answer.Length > 0 ? answer.ToString() : "Nothing on the desk holds those words.";
        },
        "Find what is on the desk by the words in it: older things people said, and passages of a long paper. Returns the number to cite.",
        """{"type":"object","required":["words"],"properties":{"words":{"type":"string","description":"Words the passage would hold."}}}""");

    internal static ITool TakenBackTool(Desk desk) => new FunctionTool(TakenBack, async (arguments, ct) =>
        {
            var (turn, item, quote, only) = Proposed(arguments);
            var changed = ToolObservations.Error($"[{item.Id}] changed since you read it. Find it again.");
            if (only is null)
                return await desk.TakeBackAsync(turn.Desk, item, quote, turn.Said, ct).ConfigureAwait(false) ? $"[{item.Id}] no longer holds." : changed;
            if (await desk.TakeBackPartAsync(turn.Desk, item, only, quote, turn.Said, ct).ConfigureAwait(false) is not { } rest) return changed;
            turn.Shown[rest.Id] = rest;
            return $"[{item.Id}] no longer holds. What still stands of it is [{rest.Id}]: {rest.Text}";
        },
        "Say that the person's new message changes or takes back something on the desk. Pass its number and the person's exact words that do so. " +
        "If the rest of it still holds, pass in 'only' the words of the item that do not.",
        """
        {"type":"object","required":["item","quote"],"properties":{
          "item":{"type":"string","description":"The number of what no longer holds."},
          "quote":{"type":"string","description":"The words of the new message that say so, copied exactly."},
          "only":{"type":"string","description":"The words of the item that no longer hold, copied exactly. Leave out when none of it holds."}
        }}
        """);

    /// <summary>Put a call to the person and answer with what they said: what an <see cref="IToolApprover"/> returns for every tool that changes
    /// something. One question at a time on a desk, and each says what the person cannot know: that the tool was started before and never answered,
    /// that it already ran for this message, or that they said yes to the same call a moment ago. Without it, an agent that goes on with a message, or
    /// that stopped waiting and calls again, gets a second yes for something that is done.</summary>
    /// <param name="call">The call to approve.</param>
    /// <param name="question">What to ask, in the application's words.</param>
    /// <param name="ask">Shows the question and returns yes or no.</param>
    /// <param name="ct">The call was given up, so the question is withdrawn.</param>
    public static async Task<ToolApprovalResult> AskAsync(ToolApprovalRequest call, string question, Func<string, CancellationToken, Task<bool>> ask, CancellationToken ct = default)
    {
        var turn = Turn.Current;
        await turn.Asking.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (StartedBefore(call.ToolName)) question += " It was started before and never answered: look whether it is done already.";
            var ran = turn.Done.Where(step => IsCallOf(step, call.ToolName)).Select(step => step.Text).ToList();
            if (ran.Count > 0) question += $" For this message it already ran: {string.Join("; ", ran)}.";
            if (turn.Allowed.Any(before => before.ToolName == call.ToolName && SameArguments(before.ArgumentsJson, call.ArgumentsJson))) question += " You said yes to the same a moment ago.";
            if (!await ask(question, ct).ConfigureAwait(false)) return ToolApprovalResult.Deny("the person said no");
            turn.Allowed.Enqueue(call);   // before the next question is put, which may be the same one
            return ToolApprovalResult.Approve;
        }
        finally { turn.Asking.Release(); }
    }

    private static bool SameArguments(string one, string other)
    {
        try { return JsonNode.DeepEquals(JsonNode.Parse(one), JsonNode.Parse(other)); }
        catch (JsonException) { return one == other; }
    }

    /// <summary>Whether an earlier turn started this tool and was cut off before it answered, so it may have done its work already.
    /// <see cref="AskAsync"/> says so to the person: a model told not to run it twice may still try.</summary>
    /// <param name="toolName">The tool about to run.</param>
    public static bool StartedBefore(string toolName) => Turn.Current.Unanswered.Any(step => IsCallOf(step, toolName));

    /// <summary>Whether a step is a call of this tool. An agent words a call of a tool it is served in its own way, ending in the tool's name
    /// (<c>mcp__lyntai__calendar_book</c>); where the application ran it, the record has the tool's own.</summary>
    internal static bool IsCallOf(SessionContextEntry step, string tool)
    {
        if (step.Tool is { } ran) return ran == tool;
        if (step.Subject is not { } said || !said.EndsWith(tool, StringComparison.OrdinalIgnoreCase)) return false;
        var before = said[..^tool.Length];
        return before.Length == 0 || before.EndsWith("__", StringComparison.Ordinal) || !(char.IsLetterOrDigit(before[^1]) || before[^1] is '_' or '-');
    }

    /// <summary>What to ask the person before <see cref="TakenBack"/> runs.</summary>
    /// <exception cref="InvalidOperationException">The proposal is not one the tool would run, so there is nothing to ask.</exception>
    public static string QuestionFor(string arguments)
    {
        var (_, item, quote, only) = Proposed(arguments);
        return $"You said \"{quote}\". Stop relying on {(only is null ? "all of" : $"\"{only}\" in")} [{item.Id}] {item.Title ?? $"{item.By}: \"{item.Text}\""}?";
    }

    // a model may be wrong about what was said, so its claim is checked against the message itself before anyone is asked
    private static (Turn Turn, DeskItem Item, string Quote, string? Only) Proposed(string arguments)
    {
        var turn = Turn.Current;
        var id = Read(arguments, "item").Trim('[', ']', ' ');
        var quote = Read(arguments, "quote").Trim();
        if (id == turn.Said.Id || !turn.Shown.TryGetValue(id, out var item))
            throw new InvalidOperationException($"[{id}] is not something you were shown that the new message could take back.");
        if (!turn.Said.Text.Contains(quote, StringComparison.Ordinal))
            throw new InvalidOperationException("The quote is not in the person's new message. Copy their exact words.");
        using var json = JsonDocument.Parse(arguments);
        var only = json.RootElement.TryGetProperty("only", out var words) && words.ToString().Trim() is { Length: > 0 } some && some != item.Text.Trim() ? some : null;
        if (only is not null && !item.Text.Contains(only, StringComparison.Ordinal))
            throw new InvalidOperationException($"\"{only}\" is not in [{id}]. Copy its exact words, or leave 'only' out.");
        return (turn, item, quote, only);
    }

    /// <summary>One argument a model passed, as text.</summary>
    /// <exception cref="ArgumentException">It is missing or blank; the loop hands the model this message and goes on.</exception>
    public static string Read(string arguments, string name)
    {
        using var json = JsonDocument.Parse(arguments);
        var text = json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty(name, out var value) ? value.ToString() : "";
        return string.IsNullOrWhiteSpace(text) ? throw new ArgumentException($"'{name}' is required.") : text;
    }
}
