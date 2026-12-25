using System.Globalization;
using Lyntai.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Lyntai.Inference.Budgeting;

/// <summary>The one budget check: the applicable accumulated totals against the configured caps, global
/// then per-consumer, reading a total only when a cap needs it. Shared by the text door
/// and the generic router's governance (the D77 rule: share the engine-independent correctness logic).</summary>
internal static class BudgetGate
{
    /// <summary>The refusal reason when a cap that applies to <paramref name="consumer"/> has been reached,
    /// else null. The ceiling is soft — the call that crosses a cap still runs; the next one is refused.</summary>
    /// <param name="budget">The caps.</param>
    /// <param name="tracker">The ledger the totals are read from.</param>
    /// <param name="consumer">Whose bucket, beside the global one.</param>
    /// <param name="logger">One line per refusal.</param>
    /// <param name="ct">Caller cancellation; propagates.</param>
    internal static async ValueTask<string?> OverBudgetAsync(
        BudgetOptions budget, IUsageTracker tracker, string consumer, ILogger logger, CancellationToken ct)
    {
        if (budget.MaxCostUsd is not null || budget.MaxTokens is not null)
        {
            var global = await tracker.TotalAsync(ct: ct).ConfigureAwait(false);
            if (budget.MaxCostUsd is { } gc && global.CostUsd >= gc)
                return Refuse("global cost budget", gc, logger);
            if (budget.MaxTokens is { } gt && global.TotalTokens >= gt)
                return Refuse("global token budget", gt, logger);
        }

        if (budget.PerConsumer.TryGetValue(consumer, out var cb)
            && (cb.MaxCostUsd is not null || cb.MaxTokens is not null))
        {
            var mine = await tracker.TotalAsync(consumer, ct).ConfigureAwait(false);
            if (cb.MaxCostUsd is { } cc && mine.CostUsd >= cc)
                return Refuse($"consumer '{consumer}' cost budget", cc, logger);
            if (cb.MaxTokens is { } cct && mine.TotalTokens >= cct)
                return Refuse($"consumer '{consumer}' token budget", cct, logger);
        }

        return null;
    }

    /// <summary>Admit one call: reserve when the tracker can (<see cref="IReservingUsageTracker"/>) and a hold is
    /// configured, else the soft <see cref="OverBudgetAsync"/> check. Settle the admission once the call ends:
    /// <see cref="BudgetAdmission.SettleAsync"/> with an answer, else <see cref="BudgetAdmission.SettleUnansweredAsync"/>
    /// in a <c>finally</c>, so a throw or a cancellation releases the hold.</summary>
    internal static async ValueTask<BudgetAdmission> AdmitAsync(
        BudgetOptions budget, IUsageTracker tracker, string consumer, ILogger logger, CancellationToken ct)
    {
        if (tracker is not IReservingUsageTracker ledger || (budget.ReserveCostUsd is null && budget.ReserveTokens is null))
            return new BudgetAdmission(
                await OverBudgetAsync(budget, tracker, consumer, logger, ct).ConfigureAwait(false),
                tracker, consumer, null, null, logger);

        budget.PerConsumer.TryGetValue(consumer, out var cb);
        var caps = new UsageCaps(budget.MaxCostUsd, budget.MaxTokens, cb?.MaxCostUsd, cb?.MaxTokens);
        if (!caps.HasGlobal && !caps.HasConsumer)
            return new BudgetAdmission(null, tracker, consumer, null, null, logger);

        var result = await ledger.ReserveAsync(new UsageReservationRequest(
            consumer, new ProviderUsage(budget.ReserveTokens ?? 0, 0, budget.ReserveCostUsd), caps,
            Expiry.After(DateTimeOffset.UtcNow, budget.ReservationLifetime)), ct).ConfigureAwait(false);
        if (result.Reservation is { } held)
            return new BudgetAdmission(null, tracker, consumer, ledger, held, logger);

        var reason = result.ExceededCap switch
        {
            UsageCap.GlobalTokens => Refuse("global token budget", caps.MaxTokens ?? 0, logger),
            UsageCap.ConsumerCost => Refuse($"consumer '{consumer}' cost budget", caps.ConsumerMaxCostUsd ?? 0, logger),
            UsageCap.ConsumerTokens => Refuse($"consumer '{consumer}' token budget", caps.ConsumerMaxTokens ?? 0, logger),
            _ => Refuse("global cost budget", caps.MaxCostUsd ?? 0, logger),
        };
        return new BudgetAdmission(reason, tracker, consumer, null, null, logger);
    }

    private static string Refuse(string label, double cap, ILogger logger)
    {
        var reason = $"{label} of {cap.ToString(CultureInfo.InvariantCulture)} reached";
        logger.LogInformation("usage budget refusal: {Reason}", reason);
        LyntaiDiagnostics.RecordBudgetRefusal(label);
        return reason;
    }
}

/// <summary>One call's passage through <see cref="BudgetGate.AdmitAsync"/>: refused, admitted on the soft check, or
/// admitted on a hold that <see cref="SettleAsync"/> must reconcile.</summary>
internal sealed class BudgetAdmission(
    string? refusal, IUsageTracker tracker, string consumer, IReservingUsageTracker? ledger, UsageReservation? held,
    ILogger logger)
{
    private int _settled;

    /// <summary>Why the call is refused, or null when it may run.</summary>
    public string? Refusal { get; } = refusal;

    /// <summary>Account for what the call spent. Always with no cancellation: the money is spent when the call
    /// returns, so a caller who cancelled meanwhile must neither keep a hold nor lose the ledger line. A hold is
    /// reconciled ONCE; anything after that, or on the soft path, is recorded. Null records nothing. A ledger that fails
    /// is heard: spend no cap will ever count must not pass unseen.</summary>
    public ValueTask SettleAsync(ProviderUsage? usage)
    {
        if (held is not null && Interlocked.Exchange(ref _settled, 1) == 0)
            return ledger!.ReconcileAsync(held, usage, CancellationToken.None);
        return usage is null ? ValueTask.CompletedTask : tracker.RecordAsync(consumer, usage, CancellationToken.None);
    }

    /// <summary>As <see cref="SettleAsync"/>, for a call that ended with no answer: cancelled, thrown, refused after its
    /// hold, or a stream left early. A ledger that fails is logged with what it did not record, because the caller must
    /// get the end their call had and not the ledger's; a hold it could not release lapses at its expiry.</summary>
    public async ValueTask SettleUnansweredAsync(ProviderUsage? usage)
    {
        try
        {
            await SettleAsync(usage).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "usage ledger: an unanswered call by {Consumer} could not be settled; not recorded: {Usage}",
                consumer, usage?.ToString() ?? "nothing, the backends reported none");
        }
    }
}
