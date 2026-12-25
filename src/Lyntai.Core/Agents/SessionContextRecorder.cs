using System.Text;
using System.Text.Json;
using Lyntai.Inference;
using Lyntai.Text;

namespace Lyntai.Agents;

/// <summary>Keeps what one turn did as entries of a <see cref="SessionContext"/>, from the two places that know: the events of its stream,
/// and <see cref="ToolInvocation"/>, which runs the application's own tools.
/// <para><b>A tool is written down when it is begun</b>, <see cref="SessionContextEntry.Unfinished"/>, and its answer replaces that
/// entry. So a turn that was stopped, or whose process died, leaves a step nobody knows the end of, and never one that reads as
/// done. A call of the application's own tool is told by both places and kept as one step: what the application says of it stands.</para>
/// <para>The list of what is left to do is kept each time it changes, and the agent's last words when the turn ends. Thinking,
/// diagnostics and a subagent's own words and tools are not kept; the call that spawned it is. Nothing here is cancelled with the
/// turn: what already happened is still written. One recorder is one turn, its events in order.</para></summary>
internal sealed class SessionContextRecorder : IToolCallJournal
{
    private sealed class Step(SessionContextEntry entry)
    {
        public SessionContextEntry Entry { get; set; } = entry;
        public ToolCall? Announced { get; set; }
        public RecordedToolCall? Call { get; set; }
        public bool Answered { get; set; }
        public bool Heard { get; set; }   // the agent has had its result, whatever it was told
    }

    private readonly Func<SessionContextNote, Task<SessionContextEntry>> _append;
    private readonly string _contextId;
    private readonly int _stepCharacters;
    private readonly SemaphoreSlim _one = new(1, 1);   // a served tool is called beside the stream
    private readonly List<Step> _steps = [];
    private readonly HashSet<string> _running = new(StringComparer.Ordinal);
    private readonly StringBuilder _streamed = new();
    private readonly SessionContextEntry? _planBefore;
    private TaskCompletionSource? _quiet;
    private AgentConversationSource _conversation;
    private Step? _lastAnnounced;
    private string? _planId;
    private string? _plan;
    private volatile int _open;
    private volatile bool _over;

    /// <param name="contextId">Which context.</param>
    /// <param name="conversation">Whose turn it is.</param>
    /// <param name="before">The context the turn starts from.</param>
    /// <param name="stepCharacters">The most characters kept of a call's arguments and of its answer.</param>
    /// <param name="append">Keeps a note as an agent's entry and returns it.</param>
    /// <param name="at">When the events it is handed happened; null = as they are kept.</param>
    public SessionContextRecorder(string contextId, AgentConversationSource conversation, SessionContext before, int stepCharacters,
        Func<SessionContextNote, Task<SessionContextEntry>> append, DateTimeOffset? at = null)
    {
        (_contextId, _conversation, _stepCharacters) = (contextId, conversation, stepCharacters);
        _append = note => append(at is null ? note : note with { At = at });
        _planBefore = before.Live.LastOrDefault(e => e.Kind == SessionContextKind.Plan && e.Author == SessionContextAuthor.Agent);
        (_planId, _plan) = (_planBefore?.Id, _planBefore?.Text);
    }

    /// <summary>Whether a tool was begun and has not answered: a turn stopped now leaves a step nobody knows the end of.</summary>
    public bool InAStep => _open > 0;

    /// <summary>Whether the turn's end is kept, its own or one it was given.</summary>
    public bool Ended => _over;

    /// <summary>Keep what this event says, if it says anything the next agent needs. Await it before reading the stream on: a loop in
    /// this process runs a tool only once its call has been taken.</summary>
    public async Task AddAsync(AgentStreamEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        await _one.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_over) await AddCoreAsync(e).ConfigureAwait(false);   // a door may print after the terminal; the turn is closed
        }
        finally { Release(); }
    }

    private async Task AddCoreAsync(AgentStreamEvent e)
    {
        switch (e)
        {
            case SessionStarted s:
                if (s.Announced) _streamed.Clear();   // a retried attempt: its words replace the failed one's
                _conversation = _conversation with { SessionId = s.SessionId };
                break;
            case TextDelta { ParentCallId: null } t:
                _streamed.Append(t.Text);
                break;
            case ToolCall { ParentCallId: null } call:
                _streamed.Clear();
                // the application may have been called before the agent's word of it was read
                _lastAnnounced = _steps.Find(s => s.Announced is null && s.Call is { } ran && ServedCall.Is(call, ran.ToolName, ran.ArgumentsJson!));
                if (_lastAnnounced is null)
                    _steps.Add(_lastAnnounced = new Step(await _append(new(SessionContextKind.Step, StepWords.Call(call.Name, call.ArgumentsJson, _stepCharacters))
                    {
                        Subject = call.Name, Reference = call.CallId, Conversation = _conversation, Unfinished = true,
                    }).ConfigureAwait(false)));
                _lastAnnounced.Announced = call;
                break;
            case ToolResult { ParentCallId: null } result:
                _streamed.Clear();
                var step = result.CallId is null ? _lastAnnounced : _steps.Find(s => s.Announced?.CallId == result.CallId);
                if (step == _lastAnnounced) _lastAnnounced = null;
                if (step is { Call: { } own })
                {
                    // what the application says of its own tool stands: an agent that stopped waiting does not know how it ended
                    step.Heard = true;
                    if (!_running.Contains(own.Key)) _steps.Remove(step);
                    break;
                }
                await _append(new(SessionContextKind.Step,
                    $"{step?.Entry.Text ?? "(a call whose start was not seen)"} -> {StepWords.Answer(result.Content, result.IsError, _stepCharacters)}")
                {
                    Subject = step?.Entry.Subject, Reference = result.CallId, Conversation = _conversation, Supersedes = step?.Entry.Id,
                }).ConfigureAwait(false);
                if (step is not null) _steps.Remove(step);
                break;
            case PlanUpdated { Entries.Count: > 0 } p when StepWords.Plan(p.Entries) + StepWords.LeftBy(_planBefore, _conversation, p.Entries) is var plan && plan != _plan:
                _planId = (await _append(new(SessionContextKind.Plan, plan) { Conversation = _conversation, Supersedes = _planId })
                    .ConfigureAwait(false)).Id;
                _plan = plan;
                break;
            case SessionEnded end:
                _over = true;
                if (!string.IsNullOrEmpty(end.SessionId)) _conversation = _conversation with { SessionId = end.SessionId };
                await LastWordsAsync(end.FinalText, end is { IsError: false, Verdict: ProviderVerdict.Ok } ? null
                    : $"(the turn failed: {(end.Failure?.Kind.ToString() ?? end.Verdict.ToString()).ToLowerInvariant()})").ConfigureAwait(false);
                break;
        }
    }

    /// <inheritdoc />
    public async Task<RecordedToolCall> BeginAsync(string tool, string argumentsJson, string? callId)
    {
        await _one.WaitAsync().ConfigureAwait(false);
        try
        {
            var step = _steps.Find(s => s.Call is null && s.Announced is { } said && (callId is not null && said.CallId is not null
                ? said.CallId == callId
                : said.CallId is null && string.Equals(said.Name, tool, StringComparison.OrdinalIgnoreCase) || ServedCall.Is(said, tool, argumentsJson)));
            var entry = await _append(new(SessionContextKind.Step, StepWords.Call(tool, argumentsJson, _stepCharacters))
            {
                Subject = tool, Reference = callId ?? step?.Announced?.CallId, Conversation = _conversation, Supersedes = step?.Entry.Id, Unfinished = true,
                Tool = tool, Arguments = ContextHeadComposer.Characters(argumentsJson) <= _stepCharacters ? argumentsJson : null,
            }).ConfigureAwait(false);
            if (step is null) _steps.Add(step = new Step(entry));
            step.Entry = entry;
            step.Call = SessionContextLog.CallOf(_contextId, entry) with { ArgumentsJson = argumentsJson };
            _running.Add(step.Call.Key);
            return step.Call;
        }
        finally { Release(); }
    }

    /// <inheritdoc />
    public async Task EndAsync(RecordedToolCall call, string? observation)
    {
        await _one.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_steps.Find(s => s.Call?.Key == call.Key) is not { } step) return;
            if (step.Heard) _steps.Remove(step);
            if (observation is null) return;
            var failed = ToolObservations.IsError(observation);
            step.Entry = await _append(new(SessionContextKind.Step, $"{StepWords.Call(call.ToolName, call.ArgumentsJson!, _stepCharacters)} -> "
                + StepWords.Answer(failed ? observation[ToolObservations.ErrorPrefix.Length..] : observation, failed, _stepCharacters))
            {
                Subject = call.ToolName, Tool = call.ToolName, Reference = step.Entry.Reference, Supersedes = step.Entry.Id,
                // once the agent has gone it is of no conversation: none has heard it
                Conversation = _over ? null : _conversation, By = _over ? SessionContextLog.TheApplication : null,
            }).ConfigureAwait(false);
            step.Answered = true;
        }
        finally
        {
            _running.Remove(call.Key);
            if (_running.Count == 0) _quiet?.TrySetResult();
            Release();
        }
    }

    /// <summary>Done once no tool of the application's runs for this turn any more: until then nobody may ask what became of its call.</summary>
    public async Task QuietAsync()
    {
        await _one.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_running.Count == 0) return;
            _quiet ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        finally { Release(); }
        await _quiet.Task.ConfigureAwait(false);
    }

    /// <summary>The stream stopped with no end of its own: it was cancelled, abandoned or handed over. Does nothing after an end.</summary>
    /// <param name="why">How it stopped, in brackets; null = before it ended, and that is all there is to say.</param>
    public async Task StopAsync(string? why = null)
    {
        await _one.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_over) return;
            _over = true;
            await LastWordsAsync(null, why ?? "(the turn was stopped before it ended)").ConfigureAwait(false);
        }
        finally { Release(); }
    }

    private void Release()
    {
        _open = _steps.Count(s => !s.Answered);
        _one.Release();
    }

    private Task<SessionContextEntry> LastWordsAsync(string? finalText, string? cutOff)
    {
        var said = !string.IsNullOrWhiteSpace(finalText) ? finalText : _streamed.ToString();
        var text = string.IsNullOrWhiteSpace(said) ? cutOff ?? "(the turn ended without a word)" : cutOff is null ? said.Trim() : $"{said.Trim()}\n{cutOff}";
        return _append(new(SessionContextKind.Standing, text) { Conversation = _conversation, Unfinished = cutOff is not null });
    }
}

/// <summary>Whether an agent's own word for a call means one the application was asked to run. An agent names a served tool in its own
/// way (<c>mcp__hall__book</c>, <c>hall: book</c>, or a server and a tool beside each other), so the name must end in the tool's and the
/// arguments must be the same; anything else is another step.</summary>
internal static class ServedCall
{
    public static bool Is(ToolCall said, string tool, string argumentsJson)
    {
        try
        {
            using var words = JsonDocument.Parse(said.ArgumentsJson);
            using var given = JsonDocument.Parse(argumentsJson);
            var root = words.RootElement;
            var isObject = root.ValueKind == JsonValueKind.Object;
            var update = isObject && root.TryGetProperty("toolCallId", out _);
            var raw = update && root.TryGetProperty("rawInput", out var input) ? input : default;

            if (!Names(said.Name, tool) && !(update && Names(JsonExtract.StringProperty(root, "title"), tool)) && !Beside(root, tool) && !Beside(raw, tool)) return false;
            return Same(root) || Same(raw) || Same(Arguments(root)) || Same(Arguments(raw));

            bool Same(JsonElement element) => element.ValueKind != JsonValueKind.Undefined && JsonElement.DeepEquals(element, given.RootElement);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool Names(string? said, string tool)
    {
        if (said is null || !said.EndsWith(tool, StringComparison.Ordinal)) return false;
        var before = said[..^tool.Length];
        return before.Length == 0 || before.EndsWith("__", StringComparison.Ordinal) || !(char.IsLetterOrDigit(before[^1]) || before[^1] is '_' or '-');
    }

    private static bool Beside(JsonElement element, string tool) =>
        JsonExtract.StringProperty(element, "server") is not null && JsonExtract.StringProperty(element, "tool") == tool;

    private static JsonElement Arguments(JsonElement element) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty("arguments", out var value) ? value : default;
}

/// <summary>A tool's call and its answer as a reader needs them.</summary>
internal static class StepWords
{
    public static string Call(string name, string argumentsJson, int max)
    {
        var (title, arguments) = Protocol(argumentsJson, "rawInput");
        var given = title is null ? argumentsJson : arguments;
        return string.IsNullOrWhiteSpace(given) || max == 0 ? title ?? name : $"{title ?? name} {Cut(given, max)}";
    }

    public static string Answer(string content, bool failed, int max)
    {
        if (max == 0) return failed ? "failed" : "answered";
        var answer = Cut((Update(content, _ => "") is null ? content : Said(content) ?? Protocol(content, "rawOutput").Member ?? "").Trim(), max);
        return failed ? $"failed: {answer}" : answer.Length == 0 ? "answered with nothing" : answer;
    }

    public static string Plan(IReadOnlyList<PlanEntry> entries) => string.Join('\n', entries.Select(e => (e.Status switch
    {
        PlanEntryStatus.Completed => "[x] ",
        PlanEntryStatus.InProgress => "[~] ",
        PlanEntryStatus.Pending => "[ ] ",
        _ => "[?] ",
    }) + ContextHeadComposer.Flatten(e.Content, int.MaxValue)));

    /// <summary>What an earlier list still had to do and a newcomer's own list says nothing of, as lines to follow it: a list is whole for
    /// the conversation that makes it and knows nothing of another's. The same conversation may drop its own items, never another's.</summary>
    /// <param name="before">The list as it stood when the turn began; null when there was none.</param>
    /// <param name="now">Whose new list it is.</param>
    /// <param name="entries">The new list.</param>
    public static string LeftBy(SessionContextEntry? before, AgentConversationSource now, IReadOnlyList<PlanEntry> entries)
    {
        if (before is null) return "";
        var own = now.SessionId is not null && before.Conversation == now;
        var named = entries.Select(e => ContextHeadComposer.Flatten(e.Content, int.MaxValue)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var left = new StringBuilder();
        foreach (var line in before.Text.Split('\n'))
        {
            if (line.Length < 5 || line.StartsWith("[x] ", StringComparison.Ordinal)) continue;
            var mark = line.LastIndexOf(LeftMark, StringComparison.Ordinal);
            if (own && mark < 0 || named.Contains(mark < 0 ? line[4..] : line[4..mark])) continue;
            left.Append('\n').Append(line);
            if (mark < 0) left.Append(LeftMark).Append(before.Conversation?.ProviderId ?? "an earlier agent").Append(')');
        }
        return left.ToString();
    }

    private const string LeftMark = " (left by ";

    private static string Cut(string text, int max) => ContextHeadComposer.Characters(text) is var length && length <= max
        ? text
        : $"{ContextHeadComposer.Take(text, max)}… ({length} characters in all)";

    // the Agent Client Protocol's door hands on the update itself, an object that names its call: its title and what it was given
    private static (string? Title, string? Member) Protocol(string json, string member) =>
        Update(json, root => (Text(root, "title"), root.TryGetProperty(member, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetRawText() : null));

    private static string? Said(string json) => Update(json, root =>
    {
        if (!root.TryGetProperty("content", out var parts) || parts.ValueKind != JsonValueKind.Array) return null;
        var said = parts.EnumerateArray().Select(p => p.ValueKind == JsonValueKind.Object && p.TryGetProperty("content", out var c)
            && c.ValueKind == JsonValueKind.Object ? Text(c, "text") : null).Where(t => t is not null).ToList();
        return said.Count == 0 ? null : string.Join('\n', said);
    });

    private static string? Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static T? Update<T>(string json, Func<JsonElement, T?> read)
    {
        if (!json.Contains("\"toolCallId\"", StringComparison.Ordinal)) return default;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("toolCallId", out _) ? read(doc.RootElement) : default;
        }
        catch (JsonException)
        {
            return default;
        }
    }
}
