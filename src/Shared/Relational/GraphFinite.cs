using Lyntai.Memory;

namespace Lyntai.Storage.Relational;

/// <summary>A non-finite number a graph write carries, read as none (<c>docs/DECISIONS.md</c> D408), for both relational graph
/// stores; the in-process stores read it the same way in their shared state, since Core's internals do not reach an adapter.
/// Each fallback is the record's own default, so it cannot drift from what a write stating none gets.</summary>
internal static class GraphFinite
{
    private static readonly GraphEdgeWrite UnstatedLink = new(0, 0);
    private static readonly GraphTouch UnstatedTouch = new(0, 0);

    /// <summary>A link's weight where finite, else <see cref="GraphEdgeWrite.Weight"/>'s default.</summary>
    public static double Weight(double weight) => double.IsFinite(weight) ? weight : UnstatedLink.Weight;

    /// <summary>A difficulty where finite, else <see cref="GraphTouch.Difficulty"/>'s default, the neutral one.</summary>
    public static double Difficulty(double difficulty) => double.IsFinite(difficulty) ? difficulty : UnstatedTouch.Difficulty;

    /// <summary>A written stability where finite, else UNSET: zero, which the curve reads as the policy's initial stability (D412).</summary>
    public static double Stability(double stability) => double.IsFinite(stability) ? stability : 0;

    /// <summary>A touch's stability where finite, else null: the statement then keeps the stored one (D412).</summary>
    public static double? Touched(double stability) => double.IsFinite(stability) ? stability : null;

    /// <summary>The initial stability a prune reads an unset entry as, where it is a finite number above zero, else null, which leaves
    /// one unjudged on the ratio (<see cref="IInitialStabilityMemoryGraphStore"/>).</summary>
    public static double? Unset(double? initialStability) =>
        initialStability is double s && double.IsFinite(s) && s > 0 ? s : null;
}
