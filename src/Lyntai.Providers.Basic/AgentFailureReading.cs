using Lyntai.Agents;

namespace Lyntai.Providers.Basic;

/// <summary>What every agent door here does with a failure its own fields stated, whichever vendor's they are: rank the
/// readings, let a sentence fill only what they left open, and build the two failures more than one door reads. What a
/// field MEANS stays in that vendor's reader.</summary>
internal static class AgentFailureReading
{
    /// <summary>The most severe reading among a door's fields (limit, then access, then transient, then fatal), else
    /// the sentence, else fatal; a sentence that agrees with the field's kind fills what the field left open and
    /// never overrides it.</summary>
    /// <param name="readings">What each of the door's fields read as; null for a field that said nothing.</param>
    /// <param name="sentence">The door's words read as a failure, or null.</param>
    /// <param name="unreadBy">The <see cref="AgentFailure.By"/> of a failure no field and no sentence read.</param>
    public static AgentFailure Merge(IEnumerable<AgentFailure?> readings, AgentFailure? sentence, string unreadBy)
    {
        var fields = readings
            .OfType<AgentFailure>()
            .OrderBy(f => Rank(f.Kind))
            .ThenBy(f => f.Restriction is null ? 1 : 0)
            .ToList();
        if (fields.Count == 0)
            return sentence is { } s ? s with { By = $"{unreadBy}:{s.By}" } : new AgentFailure(AgentFailureKind.Fatal, unreadBy);

        var field = fields[0];
        if (field.Kind == AgentFailureKind.Access)
        {
            // the field's reading and the words' stay apart: the first field that stated one, and what a sentence that
            // reads as access implies
            var stated = fields.Where(f => f.Kind == AgentFailureKind.Access).Select(f => f.AccessReadings?.ByField).FirstOrDefault(r => r is not null);
            var implied = sentence is { Kind: AgentFailureKind.Access } ? sentence.AccessReadings?.ByWords : null;
            field = field with { AccessReadings = new AgentAccessReadings(stated, implied) };
        }

        if (sentence is null || sentence.Kind != field.Kind || sentence.Restriction is not { } said) return field;

        // the sentence agrees with the field's kind, so it may fill what the field left open — never override it
        var held = field.Restriction;
        return field with
        {
            Restriction = new AgentRestriction(
                held is { Cause: not RestrictionCause.Unknown } ? held.Cause : said.Cause,
                held is { Subject: not RestrictionSubject.Unknown } ? held.Subject : said.Subject,
                held is { Recovery.Kind: not RecoveryKind.Unknown } ? held.Recovery : said.Recovery)
            {
                Window = held?.Window,
                Scope = held?.Scope,
            },
        };
    }

    /// <summary>A model the agent will not run: fatal, and held against the one model on the one account — the pool
    /// skips that seat and nothing wider — until a person acts on it, since waiting does not help.</summary>
    public static AgentFailure ModelRefused(string by) => new(AgentFailureKind.Fatal, by)
    {
        Restriction = new AgentRestriction(RestrictionCause.Unknown, RestrictionSubject.Model, RestrictionRecovery.OwnerActionFor(OwnerActionReason.Configure)),
    };

    /// <summary>An access failure a field decided. <paramref name="stated"/> is what that field says of the action;
    /// null where it states none, since a failed authentication is a sign-in or a refusal alike.</summary>
    public static AgentFailure Access(string by, AccessReason? stated = null) =>
        new(AgentFailureKind.Access, by) { AccessReadings = new AgentAccessReadings(stated, null) };

    private static int Rank(AgentFailureKind kind) => kind switch
    {
        AgentFailureKind.Limit => 0,
        AgentFailureKind.Access => 1,
        AgentFailureKind.Transient => 2,
        _ => 3,
    };
}
