namespace Lyntai.Memory;

/// <summary>OPTIONAL half of <see cref="IMemoryGraphStore"/> whose prune reads an UNSET stability — a stored one of zero or less,
/// which is what a shipped store makes of a non-finite one — as the policy's initial stability, as the curve reads it
/// (<c>docs/DECISIONS.md</c> D412). <see cref="IMemoryGraphStore.PruneAsync"/> is handed no policy, so a shipped store never removes
/// an unset entry on the ratio there. Over a store without this half,
/// <see cref="Lyntai.Memory.Engines.GraphMemoryEngine.PruneAsync"/> calls that member, and an unset entry is pruned however that
/// store reads a stored zero: one that divides by a floor removes it on the first prune, though the curve still recalls it. An
/// implementer reads a stability above zero as <see cref="IMemoryGraphStore.PruneAsync"/> does and an unset one as
/// <c>initialStability</c>, so it never removes an entry the curve keeps.</summary>
public interface IUnsetPruningMemoryGraphStore : IMemoryGraphStore
{
    /// <summary><see cref="IMemoryGraphStore.PruneAsync"/>, with an unset stability read as <paramref name="initialStability"/>.</summary>
    /// <param name="engine">The owning engine's name.</param>
    /// <param name="taskKey">Consumer/purpose scope.</param>
    /// <param name="scope">Variant scope, or null for every scope of the task.</param>
    /// <param name="maxAgeOverStability">Remove past this ratio, or null to ignore it.</param>
    /// <param name="initialStability">The policy's
    /// <see cref="Lyntai.Memory.Forgetting.IMemoryRetrievabilityPolicy.InitialStability"/>; one that is not a finite number above zero
    /// leaves an unset entry unjudged on the ratio, as <see cref="IMemoryGraphStore.PruneAsync"/> does.</param>
    /// <param name="olderThan">Remove entries created longer ago than this in REAL time, or null to ignore it.</param>
    /// <param name="ct">Cancellation.</param>
    Task<int> PruneAsync(string engine, string taskKey, string? scope, double? maxAgeOverStability, double initialStability,
        TimeSpan? olderThan, CancellationToken ct = default);
}
