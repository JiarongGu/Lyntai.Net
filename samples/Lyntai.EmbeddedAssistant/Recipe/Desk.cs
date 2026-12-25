using System.Globalization;
using Lyntai.Memory;

namespace Lyntai.EmbeddedAssistant;

/// <summary>One thing on a desk: a paper someone brought, or a sentence someone said, exactly as they gave it.</summary>
/// <param name="Entry">The memory entry that holds it.</param>
public sealed record DeskItem(MemoryItem Entry)
{
    /// <summary>The number an answer cites. A changed paper is a new item with a new number.</summary>
    public string Id => Entry.Reference.Id;

    /// <summary>What still stands of the text, never shortened.</summary>
    public string Text => Entry.Content ?? Entry.Headline;

    /// <summary>A paper's title; null for something said.</summary>
    public string? Title => Entry.Metadata?.GetValueOrDefault("title");

    /// <summary>Who brought or said it.</summary>
    public string By => Entry.Metadata?.GetValueOrDefault("by") ?? "someone";

    /// <summary>When.</summary>
    public DateTimeOffset At => DateTimeOffset.TryParse(Entry.Metadata?.GetValueOrDefault("at"), CultureInfo.InvariantCulture, out var at) ? at : default;

    /// <summary>The numbers of the sentences that changed parts of it, each part now "(…)" in <see cref="Text"/>; null while it is whole.</summary>
    public string? ChangedBy => Entry.Metadata?.GetValueOrDefault("changed-by");

    /// <summary>What an answer keeps of it, to ask later whether it still holds.</summary>
    public Citation Cite() => new(Entry.Reference.Engine, Id, Entry.Revision ?? "");
}

/// <summary>An item as an answer read it.</summary>
/// <param name="Engine">The engine that holds it.</param>
/// <param name="Id">Its number.</param>
/// <param name="Revision">Its revision when it was read.</param>
public sealed record Citation(string Engine, string Id, string Revision);

/// <summary>What people brought to one matter and said about it, and which of it still holds. A desk belongs to the matter, not to a
/// person, a conversation or a model, so whoever takes over reads the same one.
/// <para>What the application already owns does not belong here: give the model a tool that reads it live.</para></summary>
public sealed class Desk
{
    private const string Papers = "papers";
    private const string Said = "said";
    private readonly IMemoryEngine _engine;
    private readonly TimeProvider _clock;

    /// <param name="engine">A graph engine, or a blend holding one.</param>
    /// <param name="clock">Stamps when something was brought or said.</param>
    /// <exception cref="NotSupportedException">The engine cannot replace or end an entry, or keep the same words twice.</exception>
    public Desk(IMemoryEngine engine, TimeProvider? clock = null)
    {
        if (engine is not IEndableMemory || engine is not ISupersedingMemory { HoldsSupersession: true }
            || engine is not IOccurrenceMemory { HoldsOccurrences: true } || engine is not IViewableMemory { HoldsView: true })
            throw new NotSupportedException($"Memory engine '{engine.Name}' cannot take back what it was told; use a graph engine.");
        (_engine, _clock) = (engine, clock ?? TimeProvider.System);
    }

    /// <summary>Put a paper on the desk.</summary>
    public Task<DeskItem> BringAsync(string desk, string by, string title, string text, CancellationToken ct = default) =>
        AddAsync(Write(desk, by, text, title), ct);

    /// <summary>Keep a sentence as it was said.</summary>
    /// <param name="desk">The matter.</param>
    /// <param name="by">Who said it.</param>
    /// <param name="words">What they said, exactly.</param>
    /// <param name="message">The message it came in: the same one again is the same sentence, under the same number. Null = it was said once more.</param>
    /// <param name="at">When it was said; null = now.</param>
    /// <param name="ct">Cancellation.</param>
    public Task<DeskItem> SayAsync(string desk, string by, string words, string? message = null, DateTimeOffset? at = null, CancellationToken ct = default) =>
        AddAsync(Write(desk, by, words, null, at, message), ct);

    /// <summary>Put a paper's new text in the place of the old, in one change. The new text has a new number.</summary>
    /// <returns>The paper as it now stands; null when it changed or was withdrawn since <paramref name="old"/> was read.</returns>
    public Task<DeskItem?> ReviseAsync(string desk, string by, DeskItem old, string text, CancellationToken ct = default) =>
        ReplaceAsync(desk, old, Write(desk, by, text, old.Title), $"revised by {by}", ct);

    /// <summary>Take some words of an item back and leave the rest standing, under a new number: "60" may go where the day stays.</summary>
    /// <param name="desk">The matter.</param>
    /// <param name="item">The item, as it was read.</param>
    /// <param name="words">The words of <see cref="DeskItem.Text"/> that no longer hold, exactly.</param>
    /// <param name="reason">Why, in the person's words where there are any.</param>
    /// <param name="by">The sentence that changed them.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>What still stands; null when the item changed or went since it was read.</returns>
    public Task<DeskItem?> TakeBackPartAsync(string desk, DeskItem item, string words, string reason, DeskItem by, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(words);
        // still said by whoever said it, when they said it
        var rest = Write(desk, item.By, item.Text.Replace(words, "(…)", StringComparison.Ordinal), item.Title, item.At);
        return ReplaceAsync(desk, item, rest with { Metadata = new Dictionary<string, string>(rest.Metadata!) { ["changed-by"] = item.ChangedBy is { } before ? $"{before}, {by.Id}" : by.Id } }, reason, ct);
    }

    /// <summary>Take an item off the desk. It stays readable by number, with the reason, and nothing reads it as true again.</summary>
    /// <param name="desk">The matter.</param>
    /// <param name="item">The item, as it was read.</param>
    /// <param name="reason">Why, in the person's words where there are any.</param>
    /// <param name="by">What replaced it, or null when nothing did.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>False when it changed or went since it was read.</returns>
    public async Task<bool> TakeBackAsync(string desk, DeskItem item, string reason, DeskItem? by = null, CancellationToken ct = default) =>
        await HoldsAsync(desk, item.Cite(), ct).ConfigureAwait(false)
        && (await ((IEndableMemory)_engine).EndAsync(desk, item.Entry.Reference, new MemoryEnding(reason)
        {
            Successor = by?.Entry.Reference, ExpectedRevision = item.Entry.Revision,
        }, ct).ConfigureAwait(false)).Outcome == MemoryEndOutcome.Ended;

    /// <summary>What holds now, oldest first: the newest items, and beside them older ones that share words with
    /// <paramref name="about"/>.</summary>
    public async Task<IReadOnlyList<DeskItem>> CurrentAsync(string desk, string? about = null, int papers = 8, int said = 20, CancellationToken ct = default)
    {
        var found = new List<MemoryItem>();
        foreach (var (scope, limit) in new[] { (Papers, papers), (Said, said) })
            foreach (var words in about is null ? new string?[] { null } : [null, about])
                found.AddRange(await RecallAsync(desk, scope, words, limit, MemoryDetail.Full, 0, ct).ConfigureAwait(false));
        return [.. found.DistinctBy(i => i.Reference).Select(i => new DeskItem(i)).OrderBy(i => i.At)];
    }

    /// <summary>The current items that share words with <paramref name="about"/>, each whole and with the passage that matched.</summary>
    public async Task<IReadOnlyList<(DeskItem Item, string Passage)>> FindAsync(string desk, string about, int limit, int passage, CancellationToken ct = default)
    {
        var found = new List<(DeskItem, string)>();
        foreach (var hit in await RecallAsync(desk, null, about, limit, MemoryDetail.Matching, passage, ct).ConfigureAwait(false))
            if (await ReadAsync(desk, hit.Reference, ct).ConfigureAwait(false) is { } item)   // a hit carries its passage alone
                found.Add((item, hit.Span?.Text ?? item.Text));
        return found;
    }

    /// <summary>One item by the reference an answer kept, whether or not it still holds; null when it is not this desk's.</summary>
    public async Task<DeskItem?> ReadAsync(string desk, Citation cited, CancellationToken ct = default) =>
        await ReadAsync(desk, new MemoryRef(cited.Engine, cited.Id), ct).ConfigureAwait(false);

    /// <summary>Whether an item is still exactly what an answer read: ending or replacing one moves its revision.</summary>
    public async Task<bool> HoldsAsync(string desk, Citation cited, CancellationToken ct = default) =>
        cited.Revision.Length > 0
        && await View(desk).RevisionOfAsync(new MemoryRef(cited.Engine, cited.Id), ct).ConfigureAwait(false) == cited.Revision;

    private async Task<IReadOnlyList<MemoryItem>> RecallAsync(string desk, string? scope, string? words, int limit, MemoryDetail detail,
        int passage, CancellationToken ct)
    {
        // Lookup: ranked by the match alone and learning nothing, so reading a desk never changes what the next reader finds
        var query = new MemoryQuery(desk, scope, words, limit, CharBudget: int.MaxValue, Detail: detail) { Lens = MemoryLenses.Lookup };
        return (await _engine.RecallAsync(passage > 0 ? query with { SpanChars = passage } : query, ct).ConfigureAwait(false)).Items;
    }

    private async Task<DeskItem?> ReadAsync(string desk, MemoryRef item, CancellationToken ct) =>
        (await View(desk).ExpandAsync(item, hops: 0, charBudget: int.MaxValue, detail: MemoryDetail.Full, ct: ct).ConfigureAwait(false)).Items
            is [var held, ..] ? new DeskItem(held.Item) : null;

    private IMemoryView View(string desk) => ((IViewableMemory)_engine).ViewOf(desk);

    private async Task<DeskItem?> ReplaceAsync(string desk, DeskItem old, MemoryWrite now, string reason, CancellationToken ct)
    {
        // asked first, because the engine throws, rather than answers, for an entry something else already replaced
        if (!await HoldsAsync(desk, old.Cite(), ct).ConfigureAwait(false)) return null;
        var done = await ((ISupersedingMemory)_engine).SupersedeAsync(
            new MemorySupersession(now, [new(old.Entry.Reference, old.Entry.Revision!)], reason), ct).ConfigureAwait(false);
        return done.Successor is { } reference ? await ReadAsync(desk, reference, ct).ConfigureAwait(false) : null;
    }

    private async Task<DeskItem> AddAsync(MemoryWrite write, CancellationToken ct)
    {
        var written = await _engine.RememberAsync(write, ct).ConfigureAwait(false);
        return written.Reference is { } reference && await ReadAsync(write.TaskKey, reference, ct).ConfigureAwait(false) is { } item
            ? item : throw new InvalidOperationException("The desk did not keep what it was given.");
    }

    // an occurrence of its own each time: "Friday" said again after "Saturday" is new, not the entry that was taken back
    private MemoryWrite Write(string desk, string by, string text, string? title, DateTimeOffset? at = null, string? message = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        var stamp = new Dictionary<string, string> { ["by"] = by, ["at"] = (at ?? _clock.GetUtcNow()).ToString("O", CultureInfo.InvariantCulture) };
        if (title is not null) stamp["title"] = title;
        return new MemoryWrite(desk, title is null ? Said : Papers, text, title, Metadata: stamp) { Occurrence = message ?? Guid.NewGuid().ToString("N") };
    }
}
