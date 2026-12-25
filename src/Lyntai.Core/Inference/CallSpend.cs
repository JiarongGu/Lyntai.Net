namespace Lyntai.Inference;

/// <summary>What one text call's attempts have reported billing, readable when the call ends with no reply to carry it.
/// A layer that must know puts its own on the request it passes down, over the one already there, and the router adds
/// each attempt as it ends. One per layer and call: a layer between that calls twice leaves each call its own.</summary>
/// <param name="outer">The one a layer above put there, told of every attempt too.</param>
internal sealed class CallSpend(CallSpend? outer)
{
    private readonly Lock _gate = new();
    private TextUsage? _total;

    /// <summary>The sum so far; null while no attempt has reported any.</summary>
    public TextUsage? Total
    {
        get { lock (_gate) return _total; }
    }

    public void Add(TextUsage? billed)
    {
        if (billed is null) return;
        lock (_gate) _total = UsageMath.Sum(_total, billed);
        outer?.Add(billed);
    }
}
