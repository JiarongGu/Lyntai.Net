using Lyntai.Inference;
namespace Lyntai.Inference.Budgeting;

/// <summary>Accumulates token/cost usage per consumer and globally — ONE ledger for every door: the text front
/// door and the generic router's governance (both <c>AddUsageBudget</c>)
/// record into it and read it to enforce caps; the app can query totals
/// (what have I spent?) or reset them at a billing-window boundary. The built-in
/// <see cref="InMemoryUsageTracker"/> is the default — register your own <see cref="IUsageTracker"/>
/// before <c>AddUsageBudget</c> to persist/share spend across processes. ASYNC by contract:
/// <see cref="TotalAsync"/> is a PRE-CALL read on every budgeted request, and a persistent tracker
/// (SQLite/Postgres/Redis/…) must not block a threadpool thread inside the async front door for it.
/// In-memory implementations just return synchronously-completed ValueTasks.</summary>
public interface IUsageTracker
{
    /// <summary>Record one call's spend under a consumer tag. The currency is the shape-neutral
    /// <see cref="ProviderUsage"/>, because this ledger serves EVERY kind — a per-shape report projects
    /// into it (<see cref="TextUsage.ToProviderUsage"/>).</summary>
    ValueTask RecordAsync(string consumer, ProviderUsage usage, CancellationToken ct = default);

    /// <summary>Accumulated totals for <paramref name="consumer"/>, or the global total across all
    /// consumers when null. Consumer identity is case-INSENSITIVE (totals aggregate across casings,
    /// matching every consumer-keyed options map).</summary>
    ValueTask<UsageTotals> TotalAsync(string? consumer = null, CancellationToken ct = default);

    /// <summary>Reset accumulated usage for <paramref name="consumer"/> (case-insensitive), or everything
    /// when null.</summary>
    ValueTask ResetAsync(string? consumer = null, CancellationToken ct = default);
}

/// <summary>A snapshot of accumulated usage: the sum of what was REPORTED. A recorded call whose
/// <see cref="ProviderUsage.CostUsd"/> is null counts in <see cref="Calls"/> and adds nothing to
/// <see cref="CostUsd"/>, so the total is the least that was spent.</summary>
public sealed record UsageTotals(long InputTokens, long OutputTokens, double CostUsd, long Calls)
{
    public static readonly UsageTotals Empty = new(0, 0, 0, 0);

    /// <summary>Input + output tokens (what the token cap is measured against).</summary>
    public long TotalTokens => InputTokens + OutputTokens;
}
