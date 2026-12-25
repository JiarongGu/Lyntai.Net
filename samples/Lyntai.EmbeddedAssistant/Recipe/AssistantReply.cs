using Lyntai.Agents;
using Lyntai.Inference;

namespace Lyntai.EmbeddedAssistant;

/// <summary>What became of a message.</summary>
/// <param name="Message">The message: its words, who wrote it, and the host's own id for it (<see cref="SessionContextRequest.Reference"/>).</param>
/// <param name="Text">The answer; empty when there is none.</param>
/// <param name="Verdict">Whether the model answered.</param>
/// <param name="Problem">Why it did not; null when it did.</param>
/// <param name="Sources">What the answer cites, each read again after it was written.</param>
/// <param name="Done">The application's own actions that ran for it, in order, before a restart too. One with no answer may have some.</param>
/// <param name="Agent">The agent that answered it, or had it last; null = the application's own model.</param>
public sealed record AssistantReply(SessionContextRequest Message, string Text, ProviderVerdict Verdict, string? Problem, IReadOnlyList<Source> Sources, IReadOnlyList<string> Done, string? Agent)
{
    /// <summary>Whether the answer cites something and all of it holds. False is not a failure: an answer read from the application's
    /// own tools, or one that says the desk does not tell, cites nothing.</summary>
    public bool Holds => Sources.Count > 0 && Sources.All(s => s.State == SourceState.Holds);
}

/// <summary>One thing an answer cites.</summary>
/// <param name="Id">The number it wrote.</param>
/// <param name="State">Whether that can be relied on now.</param>
/// <param name="Item">The item, to show the person the original words; null when there is none.</param>
public sealed record Source(string Id, SourceState State, DeskItem? Item);

/// <summary>What a cited number turned out to be.</summary>
public enum SourceState
{
    /// <summary>On the desk, exactly as the model read it.</summary>
    Holds,

    /// <summary>Changed or taken back since it was read.</summary>
    Gone,

    /// <summary>Nothing the model was shown: the number was made up.</summary>
    NeverShown,
}

/// <summary>An answer given earlier on a desk.</summary>
/// <param name="Text">The answer.</param>
/// <param name="At">When it was given.</param>
/// <param name="Sources">What it cited, as each stands now.</param>
/// <param name="Agent">The agent that gave it; null = the application's own model.</param>
public sealed record PastAnswer(string Text, DateTimeOffset At, IReadOnlyList<Source> Sources, string? Agent)
{
    /// <summary>Whether it can still be relied on: it cited something and all of it holds.</summary>
    public bool Holds => Sources.Count > 0 && Sources.All(s => s.State == SourceState.Holds);
}
