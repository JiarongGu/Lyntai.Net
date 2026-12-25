namespace Lyntai.Agents;

/// <summary>Who ran a turn: the provider, the door and the account, as the HOST names them, and the conversation it ran in. A
/// hand-over compares them to decide whether a conversation can go on (<see cref="AgentHandover"/>); Lyntai does not check that
/// they are true.</summary>
/// <param name="ProviderId">The <see cref="AgentProviderDescriptor.Id"/> the turn ran on.</param>
/// <param name="DoorId">The <see cref="AgentDoor.Id"/> it ran through. A resume token belongs to one door.</param>
/// <param name="Account">The host's name for the account, or null for the one the agent was already signed in as.
/// Opaque: two turns are on the same account only when the strings are equal.</param>
public sealed record AgentConversationSource(string ProviderId, string DoorId, string? Account = null)
{
    /// <summary>The conversation's id, which is its resume token on the same door. Null while the door has given none.</summary>
    public string? SessionId { get; init; }
}

/// <summary>Why a hand-over went the way it did: the first check that failed, or <see cref="Allowed"/>.</summary>
public enum AgentHandoverReason
{
    /// <summary>The provider, door and account are the conversation's own and the door states resume supported.</summary>
    Allowed,

    /// <summary>No recorded turn gave a session id, so there is no conversation to pick up.</summary>
    NoConversation,

    /// <summary>The target is another provider, or the newest turn ran on one other than the session's: a conversation
    /// cannot be copied into it, and a session cannot be resumed over a turn it never saw.</summary>
    ProviderChanged,

    /// <summary>The target is another door of the provider, or the newest turn ran on another door than the session's; a
    /// resume token belongs to the door that issued it.</summary>
    DoorChanged,

    /// <summary>The target is another account, or the newest turn ran on another account than the session's; the
    /// conversation lives under the one that started it.</summary>
    AccountChanged,

    /// <summary>The target provider has no such door.</summary>
    NoSuchDoor,

    /// <summary>The door states resume <see cref="AgentSupport.Unsupported"/>.</summary>
    ResumeUnsupported,

    /// <summary>The door states resume <see cref="AgentSupport.Unknown"/>: not promised, so not relied on.</summary>
    ResumeNotMeasured,
}

/// <summary>The outcome of <see cref="AgentHandover.Decide"/>: the conversation goes on, or a new one starts from the context.</summary>
/// <param name="Reason">Why.</param>
/// <param name="ResumeToken">The token to go on with; null when a new conversation starts.</param>
/// <param name="Seen">How many entries of the context the conversation has been told: everything up to the last request that reached
/// it. 0 for a new one.</param>
public sealed record AgentHandoverDecision(AgentHandoverReason Reason, string? ResumeToken, int Seen);

/// <summary>The hand-over decision: whether a conversation can go on where it is or a new one must start from the
/// <see cref="SessionContext"/>. A pure function of the context and the target's description — it moves nothing and
/// spawns nothing; <i>when</i> to hand over stays the host's.</summary>
public static class AgentHandover
{
    /// <summary>Resume only when every check holds: an entry names a session id; the target is the same provider,
    /// the same door and the same account (equal strings, or both null) as that entry's conversation, and so is the
    /// NEWEST one named — a turn that ran elsewhere after it is a turn the session never saw; and the door states
    /// <see cref="AgentAbilities.Resume"/> <see cref="AgentSupport.Supported"/>. Anything else — an unknown
    /// ability included, since unknown is not promised — is a new conversation handed the context.</summary>
    /// <param name="context">The work so far.</param>
    /// <param name="target">The provider the next turn will run on.</param>
    /// <param name="doorId">The door of <paramref name="target"/> it will run through.</param>
    /// <param name="account">The host's name for the target account; null = the default one.</param>
    public static AgentHandoverDecision Decide(
        SessionContext context, AgentProviderDescriptor target, string doorId, string? account = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(doorId);

        var entries = context.Entries;
        var at = LastIndex(entries, entries.Count - 1, e => !string.IsNullOrEmpty(e.Conversation?.SessionId));
        if (at < 0) return Fresh(AgentHandoverReason.NoConversation);
        var from = entries[at].Conversation!;
        if (Differs(from, new AgentConversationSource(target.Id, doorId, account)) is { } moved) return Fresh(moved);

        // the session saw its own turns only: a newer turn that ran elsewhere is a turn it never saw (D338)
        var newest = entries[LastIndex(entries, entries.Count - 1, e => e.Conversation is not null)].Conversation!;
        if (Differs(newest, from) is { } elsewhere) return Fresh(elsewhere);

        var door = target.Doors.FirstOrDefault(d => string.Equals(d.Id, doorId, StringComparison.Ordinal));
        if (door is null) return Fresh(AgentHandoverReason.NoSuchDoor);
        var asked = LastIndex(entries, at, e => e.Author == SessionContextAuthor.Host && e.Conversation is not null);
        return door.SupportFor(AgentAbilities.Resume) switch
        {
            // a request that left no trace of the agent's may never have reached it, so it is told again and not counted here
            AgentSupport.Supported => new AgentHandoverDecision(AgentHandoverReason.Allowed, from.SessionId, (asked < 0 ? at : asked) + 1),
            AgentSupport.Unsupported => Fresh(AgentHandoverReason.ResumeUnsupported),
            _ => Fresh(AgentHandoverReason.ResumeNotMeasured),
        };
    }

    private static AgentHandoverReason? Differs(AgentConversationSource a, AgentConversationSource b) =>
        !string.Equals(a.ProviderId, b.ProviderId, StringComparison.Ordinal) ? AgentHandoverReason.ProviderChanged
        : !string.Equals(a.DoorId, b.DoorId, StringComparison.Ordinal) ? AgentHandoverReason.DoorChanged
        : !string.Equals(a.Account, b.Account, StringComparison.Ordinal) ? AgentHandoverReason.AccountChanged
        : null;

    private static int LastIndex(IReadOnlyList<SessionContextEntry> entries, int from, Func<SessionContextEntry, bool> match)
    {
        for (var i = from; i >= 0; i--) if (match(entries[i])) return i;
        return -1;
    }

    private static AgentHandoverDecision Fresh(AgentHandoverReason reason) => new(reason, null, 0);
}
