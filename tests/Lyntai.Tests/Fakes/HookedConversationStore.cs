using Lyntai.Storage;

namespace Lyntai.Tests.Fakes;

/// <summary>A conversation store that lets a test act just before an event is written, which is where two processes meet.</summary>
/// <param name="inner">Where everything is kept.</param>
/// <param name="before">Awaited before each append, with the event's kind and payload.</param>
public sealed class HookedConversationStore(IConversationStore inner, Func<string, string, Task> before) : IConversationStore
{
    public async Task<ChatMessage> AppendMessageAsync(string threadId, string kind, string payload, string? metadata = null, CancellationToken ct = default)
    {
        await before(kind, payload);
        return await inner.AppendMessageAsync(threadId, kind, payload, metadata, ct);
    }

    public Task<ChatThread> CreateThreadAsync(string id, string? title = null, string? metadata = null, CancellationToken ct = default) => inner.CreateThreadAsync(id, title, metadata, ct);
    public Task<ChatThread?> GetThreadAsync(string id, CancellationToken ct = default) => inner.GetThreadAsync(id, ct);
    public Task<IReadOnlyList<ChatThread>> ListThreadsAsync(int limit = 100, ChatThread? after = null, CancellationToken ct = default) => inner.ListThreadsAsync(limit, after, ct);
    public Task<int> CountThreadsAsync(CancellationToken ct = default) => inner.CountThreadsAsync(ct);
    public Task SetThreadMetadataAsync(string id, string? metadata, CancellationToken ct = default) => inner.SetThreadMetadataAsync(id, metadata, ct);
    public Task<IReadOnlyList<ChatMessage>> GetMessagesAsync(string threadId, CancellationToken ct = default) => inner.GetMessagesAsync(threadId, ct);
    public Task DeleteThreadAsync(string id, CancellationToken ct = default) => inner.DeleteThreadAsync(id, ct);
}
