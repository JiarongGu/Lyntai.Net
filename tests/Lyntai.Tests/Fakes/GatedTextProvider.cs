using Lyntai.Inference;

namespace Lyntai.Tests.Fakes;

/// <summary>A text backend that blocks inside <see cref="CompleteAsync"/> until <see cref="Release"/>, so a test can
/// observe what queues at an admission gate and what does not.</summary>
public sealed class GatedTextProvider(string id) : IModelProvider
{
    private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _concurrent;

    public string Id { get; } = id;

    /// <summary>Completes when the first call is inside.</summary>
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes when TWO calls are inside at once — what an admission limit of one makes impossible.</summary>
    public TaskCompletionSource BothInside { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>How many calls are inside right now.</summary>
    public int Concurrent => Volatile.Read(ref _concurrent);

    public ProviderCapabilities Capabilities { get; } = new()
    {
        Accepts = [ProviderKinds.Text],
        Produces = [ProviderKinds.Text],
        Operations = [ProviderOperation.Complete],
    };

    public async Task<TextResponse> CompleteAsync(TextRequest req, CancellationToken ct = default)
    {
        if (Interlocked.Increment(ref _concurrent) == 2) BothInside.TrySetResult();
        Entered.TrySetResult();
        await _gate.Task.ConfigureAwait(false);
        Interlocked.Decrement(ref _concurrent);
        return new TextResponse("ok", ProviderVerdict.Ok);
    }

    /// <summary>Lets every blocked call, and every later one, through.</summary>
    public void Release() => _gate.TrySetResult();
}
