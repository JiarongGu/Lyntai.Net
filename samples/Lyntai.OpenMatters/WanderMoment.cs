using Lyntai.Memory;

namespace Lyntai.OpenMatters;

/// <summary>One thing somebody said, as it was that day. <see cref="FeelingWander.KeepAsync"/> writes it and
/// <see cref="FeelingWander.Read"/> reads it back; an entry kept any other way reads with its text alone.</summary>
/// <param name="Item">The entry that holds it; its <see cref="MemoryItem.Reach"/> says how a walk came to it.</param>
/// <param name="Words">What was said, exactly.</param>
/// <param name="At">When it was said, or null for an entry that does not say.</param>
/// <param name="Thread">What it belongs to, in the host's own naming.</param>
/// <param name="Source">Where it was said: whatever the host can open again, such as a message id.</param>
/// <param name="Felt">How it seemed to the host, where the words do not show it; never part of <paramref name="Words"/>.</param>
public sealed record WanderMoment(MemoryItem Item, string Words, DateTimeOffset? At = null, string? Thread = null,
    string? Source = null, string? Felt = null);
