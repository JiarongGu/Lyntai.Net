using System.Collections.Concurrent;
using Lyntai.Agents;

namespace Lyntai.EmbeddedAssistant;

/// <summary>The turn a tool call belongs to. A tool is one object for the whole application, so whose desk it acts on travels with the
/// call and is never an argument the model writes.</summary>
internal sealed record Turn(string Desk, DeskItem Said)
{
    private static readonly AsyncLocal<Turn?> Running = new();

    /// <summary>Every item the model was shown this turn, as it was shown: the only ones it can cite or take back.</summary>
    public ConcurrentDictionary<string, DeskItem> Shown { get; } = new();

    /// <summary>The steps an earlier turn started and never heard back from, an agent's own among them.</summary>
    public IReadOnlyList<SessionContextEntry> Unanswered { get; set; } = [];

    /// <summary>What the application's tools had already done for this message when the turn began.</summary>
    public IReadOnlyList<SessionContextEntry> Done { get; set; } = [];

    /// <summary>The calls the person has said yes to in this turn.</summary>
    public ConcurrentQueue<ToolApprovalRequest> Allowed { get; } = new();

    /// <summary>One question at a time: an agent that stopped waiting for the first may ask the same again.</summary>
    public SemaphoreSlim Asking { get; } = new(1, 1);

    public static Turn Current
    {
        get => Running.Value ?? throw new InvalidOperationException("No turn is running.");
        set => Running.Value = value;
    }
}
