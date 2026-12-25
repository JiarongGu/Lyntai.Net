namespace Lyntai.Inference;

/// <summary>Two spends added, the one rule wherever several attempts make one total: null when neither reported one, so
/// "unmetered" never reads as "free"; a cost sums when either side reported one, and stays null when neither did. Linked
/// into Core, for the routers and the loops, and into the basic providers, for a call one backend sends more than
/// once.</summary>
internal static class UsageMath
{
    public static TextUsage? Sum(TextUsage? first, TextUsage? second) =>
        first is null ? second
        : second is null ? first
        : new TextUsage(first.InputTokens + second.InputTokens, first.OutputTokens + second.OutputTokens,
            first.CacheReadTokens + second.CacheReadTokens, Cost(first.CostUsd, second.CostUsd));

    public static ProviderUsage? Sum(ProviderUsage? first, ProviderUsage? second) =>
        first is null ? second
        : second is null ? first
        : new ProviderUsage(first.InputTokens + second.InputTokens, first.OutputTokens + second.OutputTokens,
            Cost(first.CostUsd, second.CostUsd));

    private static double? Cost(double? first, double? second) =>
        first is null ? second : second is null ? first : first + second;
}
