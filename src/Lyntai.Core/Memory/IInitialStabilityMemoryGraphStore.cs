namespace Lyntai.Memory;

/// <summary>OPTIONAL half of <see cref="IMemoryGraphStore"/> whose prune reads an UNSET stability — a stored one of zero or less,
/// which is what a store makes of a non-finite one — as the policy's initial stability, as the curve reads it
/// (<c>docs/DECISIONS.md</c> D412). <see cref="IMemoryGraphStore.PruneAsync"/> cannot: nothing hands a store the policy, so there an
/// unset entry is never removed on the ratio. A store without it leaves
/// <see cref="Lyntai.Memory.Engines.GraphMemoryEngine.PruneAsync"/> on that member.</summary>
public interface IInitialStabilityMemoryGraphStore : IMemoryGraphStore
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
