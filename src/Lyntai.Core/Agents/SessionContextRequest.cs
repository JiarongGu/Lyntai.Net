namespace Lyntai.Agents;

/// <summary>How far a <see cref="SessionContextRequest"/> has got.</summary>
public enum SessionContextRequestState
{
    /// <summary>Kept, and no agent has been asked it.</summary>
    Waiting = 0,

    /// <summary>An agent was asked it and has not answered to the end. It is at work on it while the context has a holder
    /// (<see cref="SessionContextLog.HolderAsync"/>), and else was cut off: the next turn with no words goes on with it.</summary>
    Begun,

    /// <summary>An agent answered it, and nobody has said that the answer was handed back.</summary>
    Answered,

    /// <summary>Over: its answer was handed back, or it is no longer wanted. It is never asked again.</summary>
    Closed,
}

/// <summary>Something asked for whether or not an agent was free to do it (<see cref="SessionContextLog.AddRequestAsync"/>).</summary>
/// <param name="Id">Its id, unique in the context and the same in every process. No entry has it.</param>
/// <param name="Text">The words, as they were written.</param>
/// <param name="By">Who asked, as the host names them; null = nobody in particular.</param>
/// <param name="Reference">The host's name for the message it came in; null = none.</param>
/// <param name="At">When it was kept, on this machine's clock.</param>
/// <param name="State">How far it has got.</param>
/// <param name="Answer">The last words of the turn that answered it; null until one has.</param>
public sealed record SessionContextRequest(
    string Id, string Text, string? By, string? Reference, DateTimeOffset At, SessionContextRequestState State, string? Answer);
