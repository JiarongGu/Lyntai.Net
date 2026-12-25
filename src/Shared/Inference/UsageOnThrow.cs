namespace Lyntai.Inference;

/// <summary>What an attempt had been billed when it threw, carried on the exception: a cancelled resend or a cancelled
/// batch has no response to put its earlier spend on. The provider states it and the router takes it, once. Linked into
/// both, so the two agree without a public member.</summary>
internal static class UsageOnThrow
{
    private const string Key = "Lyntai.Usage";

    /// <summary>State what was billed before <paramref name="thrown"/>; null states nothing.</summary>
    public static void State(Exception thrown, object? billed)
    {
        // some runtime-owned exceptions keep a read-only Data
        if (billed is not null && !thrown.Data.IsReadOnly) thrown.Data[Key] = billed;
    }

    /// <summary>What was stated on <paramref name="thrown"/>, removed so that no second reader counts it; null when
    /// nothing was.</summary>
    public static TUsage? Take<TUsage>(Exception thrown) where TUsage : class
    {
        if (thrown.Data[Key] is not TUsage billed) return null;
        thrown.Data.Remove(Key);
        return billed;
    }
}
