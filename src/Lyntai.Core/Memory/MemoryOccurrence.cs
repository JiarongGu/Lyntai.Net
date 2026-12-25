namespace Lyntai.Memory;

/// <summary>OPTIONAL capability: an engine that can hold the same words more than once, each for its own happening
/// (<see cref="MemoryWrite.Occurrence"/>).
/// <para>A composite routes a write that states an occurrence to a member that has this, and refuses it where none does; a
/// lexical, semantic or curated engine keeps one entry per text, and throws on such a write rather than fold two happenings into
/// one.</para></summary>
public interface IOccurrenceMemory
{
    /// <summary>Whether a write stating an occurrence would be kept as its own entry. A graph engine reports whether its store
    /// implements <see cref="IOccurrenceMemoryGraphStore"/>, which a BYO store may not.</summary>
    bool HoldsOccurrences { get; }

    /// <summary>The entry a write of this content and occurrence would refresh, ended or not (<see cref="MemoryItem.Validity"/> says
    /// which), or null where it would be a new one: how a host learns that it already told the engine something. Moves nothing and
    /// teaches nothing.</summary>
    /// <param name="taskKey">The task it was written under.</param>
    /// <param name="scope">The scope it was written under.</param>
    /// <param name="content">The content, verbatim.</param>
    /// <param name="occurrence">Which happening, or null for the ordinary entry in those words.</param>
    /// <param name="ct">Cancellation, which is never swallowed.</param>
    /// <exception cref="NotSupportedException">The engine holds no occurrences.</exception>
    Task<MemoryItem?> FindAsync(string taskKey, string scope, string content, string? occurrence, CancellationToken ct = default);
}

/// <summary>OPTIONAL half of <see cref="IMemoryGraphStore"/> that tells two entries in the same words apart by
/// <see cref="GraphNodeWrite.Occurrence"/>. Without it the engine REFUSES a write that states one, since the store would refresh
/// the entry already in those words.
/// <para><b>Separate rather than a member of <see cref="IMemoryGraphStore"/></b>, as <see cref="ITemporalMemoryGraphStore"/> is: a
/// required member breaks every store an application wrote, and a store that never heard of occurrences reads every entry as having
/// none, which is correct. All four shipped stores implement it.</para>
/// <para>Implementing it owes identity on <see cref="MemoryContentKey.Of(string, string?)"/>, <see cref="GraphNode.Occurrence"/> read
/// back on every read, and <see cref="GraphNodeImport.Occurrence"/> where <see cref="IPortableMemoryGraphStore"/> is implemented
/// too.</para></summary>
public interface IOccurrenceMemoryGraphStore : IMemoryGraphStore
{
    /// <summary>The entry a write with this identity would refresh, or null where it would insert one. Reads without
    /// effect.</summary>
    /// <param name="engine">The owning engine's name.</param>
    /// <param name="taskKey">Consumer/purpose scope.</param>
    /// <param name="scope">Variant scope.</param>
    /// <param name="content">The full text, verbatim.</param>
    /// <param name="occurrence">Which happening, or null for the entry that names none.</param>
    /// <param name="ct">Cancellation.</param>
    Task<GraphNode?> FindAsync(string engine, string taskKey, string scope, string content, string? occurrence,
        CancellationToken ct = default);
}

/// <summary>What a stated occurrence is held to, and the refusal an engine that cannot hold one gives it: a dropped occurrence is
/// one happening written over another.</summary>
internal static class MemoryOccurrenceRefusal
{
    /// <summary>Why <paramref name="occurrence"/> is not one, or null where it is or none is stated.</summary>
    public static string? Problem(string? occurrence) =>
        occurrence is null || (occurrence.Length <= MemoryLimits.MaxOccurrenceChars && !string.IsNullOrWhiteSpace(occurrence))
            ? null
            : $"an occurrence is between 1 and {MemoryLimits.MaxOccurrenceChars} characters and not blank; got {occurrence.Length} characters";

    public static void ThrowIfStated(MemoryWrite write, string engine)
    {
        if (write.Occurrence is not null)
            throw new NotSupportedException(
                $"Memory engine '{engine}' keeps one entry per text, so a write stating an occurrence would land on whatever is already " +
                "in those words. Route it to a graph engine, or add one to the composite.");
    }
}
