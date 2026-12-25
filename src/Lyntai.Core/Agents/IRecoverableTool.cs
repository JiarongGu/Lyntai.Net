namespace Lyntai.Agents;

/// <summary>An optional capability of an <see cref="ITool"/>, found by type test: a tool that can say afterwards what became of a call
/// nobody has the answer of, because the turn was stopped or a process died in the middle of it. Whoever goes on with the work is then
/// told what happened, and not that nobody knows (<see cref="SessionContextLog.SettleAsync"/>).
/// <para><b>Keep <see cref="RecordedToolCall.Key"/> with what the tool does, in the same change</b>: a column of the row, the idempotency
/// key of the service it calls. <see cref="FindOutAsync"/> then looks the key up. A tool whose effect is plain from its arguments may
/// look for that instead.</para>
/// <para>Its answer may carry images, as an <see cref="IAttachmentTool"/>'s does. A tool that wraps another must offer this whenever
/// the inner one does, or its calls stay unknown.</para></summary>
public interface IRecoverableTool : ITool
{
    /// <summary>Run the call, as <see cref="ITool.InvokeAsync"/> does. Every door calls this one.</summary>
    /// <param name="call">The call. <see cref="RecordedToolCall.ArgumentsJson"/> is whole here.</param>
    /// <param name="ct">The caller's cancellation.</param>
    Task<ToolObservation> InvokeAsync(RecordedToolCall call, CancellationToken ct = default);

    /// <summary>What became of a call that was begun and never answered. Read only: it must not do the work, nor any of it. Asked when no
    /// turn runs on the work, possibly by another process than the one the call ran in, and more than once if it cannot tell.</summary>
    /// <param name="call">The call as it was written down.</param>
    /// <param name="ct">The caller's cancellation.</param>
    /// <returns>What it found. A throw reads as <see cref="ToolCallFate.Unknown"/>.</returns>
    Task<ToolCallFate> FindOutAsync(RecordedToolCall call, CancellationToken ct = default);

    async Task<string> ITool.InvokeAsync(string argumentsJson, CancellationToken ct) =>
        (await InvokeAsync(RecordedToolCall.Unrecorded(Name, argumentsJson), ct).ConfigureAwait(false)).Text;
}

/// <summary>One call of an application's own tool, as it is written down before the tool runs.</summary>
/// <param name="Key">Names this one call and no other, in every process and for good. The same tool called again with the same
/// arguments has another.</param>
/// <param name="ToolName">The tool's <see cref="ITool.Name"/>.</param>
/// <param name="ArgumentsJson">What it was given. Null in <see cref="IRecoverableTool.FindOutAsync"/> when it was longer than
/// <see cref="SessionContextOptions.StepCharacters"/> allows to keep.</param>
/// <param name="BegunAt">When it was written down.</param>
public sealed record RecordedToolCall(string Key, string ToolName, string? ArgumentsJson, DateTimeOffset BegunAt)
{
    // a call on no record still has a key of its own, so a tool has one way to run
    internal static RecordedToolCall Unrecorded(string tool, string argumentsJson) =>
        new(Guid.NewGuid().ToString("N"), tool, argumentsJson, DateTimeOffset.UtcNow);
}

/// <summary>What an <see cref="IRecoverableTool"/> found out about a call: <see cref="Done"/>, <see cref="NotDone"/> or
/// <see cref="Unknown"/>.</summary>
public sealed record ToolCallFate
{
    private ToolCallFate(bool? done, string? answer) => (WasDone, Answer) = (done, answer);

    /// <summary>Whether the work was done; null when it cannot be told.</summary>
    public bool? WasDone { get; }

    /// <summary>For a call that was done, the answer it would have given.</summary>
    public string? Answer { get; }

    /// <summary>It cannot be told. The step stays one nobody knows the end of.</summary>
    public static ToolCallFate Unknown { get; } = new(null, null);

    /// <summary>Nothing of it was done, and nothing will be: running it again does it once.</summary>
    public static ToolCallFate NotDone { get; } = new(false, null);

    /// <summary>It was done.</summary>
    /// <param name="answer">What the tool would have answered.</param>
    public static ToolCallFate Done(string answer) => new(true, answer ?? throw new ArgumentNullException(nameof(answer)));
}

/// <summary>An <see cref="IRecoverableTool"/> defined inline from two delegates, as <see cref="FunctionTool"/> is from one.</summary>
/// <param name="name">The tool's name.</param>
/// <param name="invoke">Runs the call and answers it.</param>
/// <param name="findOut">Says what became of an earlier one (<see cref="IRecoverableTool.FindOutAsync"/>).</param>
/// <param name="description">What it does and when to use it.</param>
/// <param name="parametersJsonSchema">The schema of its arguments.</param>
public sealed class RecoverableFunctionTool(
    string name,
    Func<RecordedToolCall, CancellationToken, Task<string>> invoke,
    Func<RecordedToolCall, CancellationToken, Task<ToolCallFate>> findOut,
    string? description = null,
    string? parametersJsonSchema = null) : IRecoverableTool
{
    /// <inheritdoc />
    public string Name => name;

    /// <inheritdoc />
    public string? Description => description;

    /// <inheritdoc />
    public string? ParametersJsonSchema => parametersJsonSchema;

    /// <inheritdoc />
    public async Task<ToolObservation> InvokeAsync(RecordedToolCall call, CancellationToken ct = default) =>
        new(await invoke(call, ct).ConfigureAwait(false));

    /// <inheritdoc />
    public Task<ToolCallFate> FindOutAsync(RecordedToolCall call, CancellationToken ct = default) => findOut(call, ct);
}
