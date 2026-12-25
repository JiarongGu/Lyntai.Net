namespace Lyntai.Inference;

/// <summary>What one call SPENT, whatever shape it produced — the ledger's currency.
/// <see cref="Budgeting.IUsageTracker"/> records these across every kind (a completion, an embed, a rerank, an
/// application's own), so the type is named for the PROVIDER rather than for any one call shape: a call may
/// have no tokens at all and still cost money. A per-shape report may stay richer (<see cref="TextUsage"/>
/// carries cache reads) and project into this via its <c>ToProviderUsage()</c>.</summary>
/// <param name="InputTokens">Prompt-side tokens, where the shape has them; 0 where it does not.</param>
/// <param name="OutputTokens">Completion-side tokens, where the shape has them; 0 where it does not.</param>
/// <param name="CostUsd">What the backend said it cost, when it said anything.</param>
public sealed record ProviderUsage(long InputTokens = 0, long OutputTokens = 0, double? CostUsd = null);
