using Lyntai.Agents;
using Lyntai.Inference;

namespace Lyntai.Providers.Basic;

/// <summary>The figures one agent frame's <c>usage</c> stated, each as the wire gave it: null = not stated, which is
/// not 0. A vendor maps its own field names onto this ONCE, and every figure this package reports is a projection of
/// it, so a frame is read once and its zero-filled and nullable figures cannot disagree.</summary>
/// <param name="Input">Input tokens.</param>
/// <param name="Output">Output tokens.</param>
/// <param name="CacheRead">Tokens served from a cache.</param>
/// <param name="CacheCreate">Tokens written to a cache.</param>
/// <param name="CostUsd">The cost the frame stated; never priced here.</param>
internal readonly record struct WireUsage(
    long? Input, long? Output, long? CacheRead, long? CacheCreate, double? CostUsd = null)
{
    /// <summary>The completion path's figure. Its counts are not nullable, so an unstated one reads 0; it has no slot
    /// for a cache write.</summary>
    public TextUsage ToTextUsage() => new(Input ?? 0, Output ?? 0, CacheRead ?? 0, CostUsd);

    /// <summary>An agent turn's own events, in order: the published <see cref="UsageFinal"/>, whose counts are not
    /// nullable, then the <see cref="UsageReading"/> that keeps an unstated count null — left out when the frame
    /// stated none of the four. Neither carries a cost: one the agent stated is a <see cref="SessionCost"/> of its door's.</summary>
    /// <param name="model">The model the agent stated; null when it stated none, never the one asked for.</param>
    /// <param name="measuredAt">When the frame was read.</param>
    public IReadOnlyList<AgentStreamEvent> ToTurnEvents(string? model, DateTimeOffset measuredAt)
    {
        var final = new UsageFinal(Input ?? 0, Output ?? 0, CacheRead ?? 0, CacheCreate ?? 0, model);
        return this is { Input: null, Output: null, CacheRead: null, CacheCreate: null }
            ? [final]
            : [final, new UsageReading(Input, Output, CacheRead, CacheCreate, UsageReading.Tokens, UsageScope.Turn, measuredAt)];
    }
}
