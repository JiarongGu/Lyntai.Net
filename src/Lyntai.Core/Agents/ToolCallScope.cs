namespace Lyntai.Agents;

/// <summary>Where a turn's calls of the application's own tools are written down: <see cref="ToolInvocation"/> tells it, whichever door
/// the call came through.</summary>
internal interface IToolCallJournal
{
    /// <summary>The tool is about to run. It runs only once this has returned.</summary>
    Task<RecordedToolCall> BeginAsync(string tool, string argumentsJson, string? callId);

    /// <summary>The tool has returned.</summary>
    /// <param name="call">What <see cref="BeginAsync"/> returned.</param>
    /// <param name="observation">What the model is told, after the guards; null when the call was cancelled and nobody knows how far it got.</param>
    Task EndAsync(RecordedToolCall call, string? observation);
}

/// <summary>The journal of the turn this code runs in. It flows to whatever the turn starts: the loop's tools, and a tool server started
/// inside the turn, whose requests run in the context it was started in.
/// <para>An async iterator loses it at every <c>yield return</c>, so whoever drives one sets it again before each step.</para></summary>
internal static class ToolCallScope
{
    private static readonly AsyncLocal<IToolCallJournal?> Running = new();

    public static IToolCallJournal? Current
    {
        get => Running.Value;
        set => Running.Value = value;
    }
}
