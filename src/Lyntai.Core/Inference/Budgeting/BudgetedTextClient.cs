using Lyntai.Inference;
using System.Globalization;
using Lyntai.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lyntai.Inference.Budgeting;

/// <summary>
/// Decorates the front door with token/cost governance: before each call it checks the applicable
/// accumulated total against the configured caps and, if a cap is reached, REFUSES without hitting a
/// provider (a <see cref="ProviderVerdict.Refused"/> reply / an Error stream chunk). After a call it records the
/// reported usage once, whatever the verdict: a failed reply or an Error chunk that carries usage was billed, and so
/// were the attempts of a call that was cancelled or a stream left early. Wired by <c>AddUsageBudget()</c>. The ceiling
/// is soft — the call that crosses a cap still runs (its cost isn't known until it returns); the next one is refused.
/// <para>The soft check-and-record is NOT atomic across a call, so under concurrency the cap can overshoot by
/// the combined cost of the calls in flight when it is crossed, not "one call past the cap". For a hard ceiling
/// set <see cref="BudgetOptions.ReserveCostUsd"/> (or <see cref="BudgetOptions.ReserveTokens"/>) over a tracker
/// that can reserve (<see cref="IReservingUsageTracker"/>): each call then holds that amount atomically before it
/// runs and reconciles to what it reported afterwards, released even when it throws or is cancelled.</para>
/// </summary>
public sealed class BudgetedTextClient(
    ITextClient inner, IUsageTracker tracker, LyntaiOptions options, ILogger<BudgetedTextClient>? logger = null) : DelegatingTextClient(inner)
{
    private readonly ILogger _logger = logger ?? NullLogger<BudgetedTextClient>.Instance;

    public override async Task<TextResponse> CompleteAsync(TextRequest req, CancellationToken ct = default)
    {
        var admission = await AdmitAsync(req.Consumer, ct).ConfigureAwait(false);
        if (admission.Refusal is { } reason)
            return new TextResponse("", ProviderVerdict.Refused, Detail: reason);

        var spend = new CallSpend(req.Spend);
        var settled = false;
        try
        {
            var reply = await Inner.CompleteAsync(req with { Spend = spend }, ct).ConfigureAwait(false);
            var billed = reply.Usage ?? spend.Total; // a layer beneath may answer in its own words, without the usage
            settled = true;
            await admission.SettleAsync(billed?.ToProviderUsage()).ConfigureAwait(false);
            return reply;
        }
        finally
        {
            if (!settled) await admission.SettleUnansweredAsync(spend.Total?.ToProviderUsage()).ConfigureAwait(false);
        }
    }

    public override async IAsyncEnumerable<TextChunk> StreamAsync(
        TextRequest req, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        var admission = await AdmitAsync(req.Consumer, ct).ConfigureAwait(false);
        if (admission.Refusal is { } reason)
        {
            yield return TextChunk.Error(ProviderVerdict.Refused, reason);
            yield break;
        }

        var spend = new CallSpend(req.Spend);
        var settled = false;
        try
        {
            await foreach (var chunk in Inner.StreamAsync(req with { Spend = spend }, ct).ConfigureAwait(false))
            {
                // a failed stream that reported usage was billed, so an Error terminal settles as a Final does, before
                // it is handed over: a caller reading the ledger on the terminal finds the call there
                if (chunk is { Kind: TextChunkKind.Final or TextChunkKind.Error, Usage: not null })
                {
                    settled = true;
                    await admission.SettleAsync(chunk.Usage.ToProviderUsage()).ConfigureAwait(false);
                }
                yield return chunk;
            }
        }
        finally
        {
            // the inner stream is disposed by now, so its last attempt has been counted
            if (!settled) await admission.SettleUnansweredAsync(spend.Total?.ToProviderUsage()).ConfigureAwait(false);
        }
    }

    /// <summary>Admit or refuse a call for <paramref name="consumer"/> — delegated to the ONE
    /// <see cref="BudgetGate"/> the generic router's governance shares.</summary>
    private ValueTask<BudgetAdmission> AdmitAsync(string consumer, CancellationToken ct) =>
        BudgetGate.AdmitAsync(options.Budget, tracker, consumer, _logger, ct);
}
