namespace Lyntai.Inference;

/// <summary>What a backend can be ASKED to do, in the vocabulary every domain shares.
///
/// <para>One entry per method a provider can serve, so a declaration maps to a dispatch with nothing in
/// between. A chat completion and a batch of vectors are both <see cref="Complete"/> — they differ by
/// <see cref="ProviderCapabilities.Produces"/>, which is the CONTENT type, not by the operation.</para></summary>
public enum ProviderOperation
{
    /// <summary>One request, one reply. Chat completion, a batch of vectors, a rerank.</summary>
    Complete = 0,

    /// <summary>Incremental delivery — the reply arrives in pieces.</summary>
    Stream = 1,
}

/// <summary>The content types a backend declares, in or out. Open by construction —
/// <see cref="ProviderCapabilities.Accepts"/> and <see cref="ProviderCapabilities.Produces"/> are string lists —
/// so an adapter may declare one that is not here.
///
/// <para>The library itself produces <see cref="Text"/>, <see cref="Vector"/> and <see cref="Score"/>.
/// <see cref="Image"/>, <see cref="Video"/> and <see cref="Audio"/> name what a multimodal model takes IN
/// (<see cref="TextAttachment"/>), or what an application's own <see cref="IProviderCall{TRequest,TResponse}"/>
/// serves; no backend here generates them (<c>docs/DECISIONS.md</c> D422).</para>
///
/// <para>Deliberately CONSTANTS rather than an enum, so a kind nobody has modelled yet fits without a breaking
/// contract change — the same reasoning as the free-form <c>Method</c>/<c>Version</c> values in
/// <c>docs/DECISIONS.md</c> D20.</para></summary>
public static class ProviderKinds
{
    public const string Text = "text";

    /// <summary>A still image.</summary>
    public const string Image = "image";

    /// <summary>Moving pictures, with or without an audio track.</summary>
    public const string Video = "video";

    /// <summary>Speech, music or sound effects.</summary>
    public const string Audio = "audio";

    /// <summary>What a RERANKER produces: a relevance score for a (query, document) pair. Unbounded and
    /// comparable only WITHIN one call — a cross-encoder's logit is not a probability and two models do not
    /// share a scale, so a caller ranks by it and must never threshold on it across backends.</summary>
    public const string Score = "score";

    /// <summary>What an EMBEDDER produces. It is a kind rather than an operation: a vector backend accepts
    /// text and produces vectors, as a chat backend accepts text and produces text
    /// (<c>docs/DECISIONS.md</c> D130).</summary>
    public const string Vector = "vector";
}

/// <summary>What a backend DECLARES it serves — read by a router BEFORE anything is spent.
///
/// <para><b>Capability is DATA, not a type hierarchy.</b> A backend that cannot do something declares so
/// and the router never dispatches to it; expressing the same thing as interfaces would need one type per
/// combination and still could not answer "which of your models" (<c>docs/DECISIONS.md</c> D125).</para>
///
/// <para><b>The two defaults point in OPPOSITE directions, on purpose.</b> An empty
/// <see cref="Produces"/> or <see cref="Operations"/> serves NOTHING — a backend that forgot to declare
/// must be skipped rather than handed every request. An empty <see cref="Models"/> serves ANY — an
/// aggregator fronts hundreds behind one id and cannot enumerate them.</para>
///
/// <para><b><see cref="Produces"/> is a LIST, and that is load-bearing.</b> It means one CALL returning
/// several kinds at once, as a multimodal model emitting text and an image does. It does NOT mean two endpoints
/// behind one hostname:
/// a chat model and an embedding model on one server are two registrations under two ids, each declaring its
/// one kind, so a trace can say which backend answered (<c>docs/DECISIONS.md</c> D130/D133).</para></summary>
public sealed record ProviderCapabilities
{
    /// <summary>The content types this backend takes IN (<see cref="ProviderKinds"/>), matched
    /// case-insensitively. A chat model and a vector backend both accept <c>text</c>; a vision model accepts
    /// <c>text</c> and <c>image</c>.</summary>
    public IReadOnlyList<string> Accepts { get; init; } = [];

    /// <summary>The content types this backend puts OUT. <b>This is the axis that separates the backend
    /// classes</b>: text out is a chat model, <see cref="ProviderKinds.Vector"/> out is a vector backend,
    /// <see cref="ProviderKinds.Score"/> out is a reranker. Empty serves nothing.</summary>
    public IReadOnlyList<string> Produces { get; init; } = [];

    /// <summary>How a result is DELIVERED — inline or streamed. Not what it is; that is
    /// <see cref="Produces"/>. Empty serves nothing.</summary>
    public IReadOnlyList<ProviderOperation> Operations { get; init; } = [];

    /// <summary>The models served, or EMPTY for "any" — see the type's remarks on the opposite default.</summary>
    public IReadOnlyList<string> Models { get; init; } = [];

    /// <summary>Whether the backend sends tools to the model and surfaces its calls on
    /// <c>TextResponse.ToolCalls</c>. Coarse — provider-level, not per-model: a model that ignores tools just
    /// answers in prose, which the tool loop treats as a final answer.</summary>
    public bool SupportsToolCalls { get; init; }

    /// <summary>Whether the backend's STREAM carries native tool calls.
    ///
    /// <para><b>Separate from <see cref="SupportsToolCalls"/> because the two are genuinely independent</b>:
    /// a backend can surface calls on a buffered reply while its stream drops them, which is what every
    /// provider here did before 3.0. Answering one for the other makes an agentic turn look like a plain
    /// answer — the model asks for a tool, no call chunk arrives, and the loop reports the empty prose as
    /// its final answer. That failure is silent, which is why it is its own flag.</para></summary>
    public bool SupportsStreamingToolCalls { get; init; }

    /// <summary>Whether the backend carries <c>TextRequest.JsonSchema</c> to the model ON THE WIRE — a
    /// <c>response_format</c>, a <c>format</c> — on both doors. False where the schema becomes prompt text or is
    /// dropped: the reply may still parse, but nothing held the model to the schema. Coarse, like
    /// <see cref="SupportsToolCalls"/>: a server that accepts the field and ignores it is not caught here.
    /// A <c>TextRequest.RequireNativeSupport</c> call skips a backend that declares false.</summary>
    public bool SupportsStructuredOutput { get; init; }

    /// <summary>Free-form declared limits — context window, rate. Advisory: nothing here
    /// enforces them, they are for a caller or an agent tool deciding what to ask for.</summary>
    public IReadOnlyDictionary<string, string> Limits { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Can this backend serve this request? Every clause fails CLOSED.</summary>
    /// <param name="produces">The content type WANTED back (<see cref="ProviderKinds"/>) — the axis that
    /// picks the backend class.</param>
    /// <param name="operation">How it must be delivered.</param>
    /// <param name="accepts">The content type going IN, when the caller needs to pin it. Null skips the
    /// check, which is right for the common text-in case.</param>
    /// <param name="model">The model asked for, or null for the backend's default.</param>
    public bool Supports(
        string produces, ProviderOperation operation,
        string? accepts = null, string? model = null)
    {
        if (!Produces.Contains(produces, StringComparer.OrdinalIgnoreCase)) return false;
        if (!Operations.Contains(operation)) return false;
        if (accepts is { Length: > 0 } && !Accepts.Contains(accepts, StringComparer.OrdinalIgnoreCase)) return false;
        if (model is { Length: > 0 } && Models.Count > 0 &&
            !Models.Contains(model, StringComparer.OrdinalIgnoreCase)) return false;
        return true;
    }
}
