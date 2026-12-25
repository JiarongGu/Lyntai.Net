using Lyntai.Memory;

namespace Lyntai.Companions;

/// <summary>Something that was said, exactly as it was said.</summary>
/// <param name="Entry">The memory entry that holds it.</param>
/// <param name="Stands">Whether it still holds: false once it was corrected or withdrawn.</param>
public sealed record Saying(MemoryItem Entry, bool Stands)
{
    /// <summary>The words, never shortened.</summary>
    public string Text => Entry.Content ?? Entry.Headline;

    /// <summary>Who said it.</summary>
    public string? By => Entry.Metadata?.GetValueOrDefault(SharedWords.ByKey);

    /// <summary>Which telling it was: the message or note it came in.</summary>
    public string? Source => Entry.Metadata?.GetValueOrDefault(SharedWords.SourceKey) ?? Entry.Occurrence;

    /// <summary>Why it no longer holds, as whoever corrected it put it; null while it does.</summary>
    public string? EndedBecause => Entry.Validity?.EndedReason;
}

/// <summary>What was said, kept once for every companion to read, in a task of its own. The application writes here, what a companion says
/// aloud included; what a companion makes of the words is its own (<see cref="Companion"/>).
/// <para>Every write names its telling in the application's own ids, and the same telling again writes nothing, so an application may
/// replay its events at every start.</para></summary>
public sealed class SharedWords
{
    internal const string ByKey = "by";
    internal const string SourceKey = "source";
    private const string Said = "said";
    private readonly IMemoryEngine _engine;
    private readonly IMemoryView _view;

    /// <param name="engine">A graph engine, or a blend holding one.</param>
    /// <param name="task">The task the words are kept under; no companion or project uses it.</param>
    /// <exception cref="NotSupportedException">The engine cannot end or replace an entry, keep the same words twice, hold a re-check or
    /// read an entry back.</exception>
    public SharedWords(IMemoryEngine engine, string task)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentException.ThrowIfNullOrWhiteSpace(task);
        if (engine is not IEndableMemory || engine is not IConfirmableMemory
            || engine is not ISupersedingMemory { HoldsSupersession: true } || engine is not IOccurrenceMemory { HoldsOccurrences: true }
            || engine is not IViewableMemory { HoldsView: true } viewable)
            throw new NotSupportedException($"Memory engine '{engine.Name}' cannot correct what was said and keep it; use a graph engine.");
        (_engine, TaskKey, _view) = (engine, task, viewable.ViewOf(task));
    }

    /// <summary>The task the words are kept under.</summary>
    public string TaskKey { get; }

    /// <summary>A companion's own memory, over the same engine and these words.</summary>
    /// <param name="task">The companion's own task: nobody else's memory is kept under it, and no project's.</param>
    public Companion CompanionOf(string task) => new(_engine, this, task);

    /// <summary>Keep something as it was said. The same words from another person or another telling are another saying; the same words,
    /// person and telling again are the same one, which comes back as it stands now, corrected or not, and nothing is written.</summary>
    /// <param name="words">The words, verbatim.</param>
    /// <param name="by">Who said them, in a name or id that does not change.</param>
    /// <param name="source">Which telling this is, in the application's own ids: a message, a note, a session.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<Saying> KeepAsync(string words, string by, string source, CancellationToken ct = default)
    {
        var write = Write(words, by, source);
        var held = await ((IOccurrenceMemory)_engine).FindAsync(TaskKey, Said, words, write.Occurrence, ct).ConfigureAwait(false);
        var kept = held?.Reference ?? (await _engine.RememberAsync(write, ct).ConfigureAwait(false)).Reference;
        return await ReadAsync(kept, ct).ConfigureAwait(false) ?? throw new InvalidOperationException("The words were not kept.");
    }

    /// <summary>Put what was meant in the place of what was said, in one change. The first words stay readable, with the reason. No
    /// companion's understanding is touched: <see cref="Companion.ToReconsiderAsync"/> says which rest on them.</summary>
    /// <param name="old">The words, as they were read.</param>
    /// <param name="words">The correction, verbatim.</param>
    /// <param name="why">Why the first words do not hold.</param>
    /// <param name="by">Who corrected them.</param>
    /// <param name="source">Which telling the correction is.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The correction, and the same one again when this telling already made it; null, with nothing changed, when the words were
    /// otherwise corrected or withdrawn since they were read.</returns>
    public async Task<Saying?> CorrectAsync(Saying old, string words, string why, string by, string source, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(old);
        var write = Write(words, by, source);
        if (await ReadAsync(old.Entry.Reference, ct).ConfigureAwait(false) is not { } now) return null;
        if (!now.Stands)
            return now.Entry.Validity?.SupersededBy is { } successor && await ReadAsync(successor, ct).ConfigureAwait(false) is { } made
                && (made.Text, made.By, made.Source) == (words, by, source) ? made : null;
        if (now.Entry.Revision is not { } revision || revision != old.Entry.Revision) return null;
        var done = await ((ISupersedingMemory)_engine).SupersedeAsync(
            new MemorySupersession(write, [new(old.Entry.Reference, revision)], why), ct).ConfigureAwait(false);
        return done.Successor is { } stored ? await ReadAsync(stored, ct).ConfigureAwait(false) : null;
    }

    /// <summary>Take words back with nothing in their place. They stay readable, with the reason.</summary>
    /// <param name="old">The words, as they were read.</param>
    /// <param name="why">Why they are taken back.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Whether they are withdrawn for this reason; false when they were corrected, or withdrawn for another, since they were
    /// read.</returns>
    public async Task<bool> WithdrawAsync(Saying old, string why, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(old);
        ArgumentException.ThrowIfNullOrWhiteSpace(why);
        if (await ReadAsync(old.Entry.Reference, ct).ConfigureAwait(false) is not { } now) return false;
        if (!now.Stands) return now.Entry.Validity?.SupersededBy is null && now.EndedBecause == why.Trim();
        return (await ((IEndableMemory)_engine).EndAsync(TaskKey, old.Entry.Reference,
            new MemoryEnding(why) { ExpectedRevision = old.Entry.Revision }, ct).ConfigureAwait(false)).Outcome == MemoryEndOutcome.Ended;
    }

    /// <summary>One saying by its reference, whether or not it still holds; null when it is not among these words.</summary>
    /// <param name="words">Its reference.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<Saying?> ReadAsync(MemoryRef words, CancellationToken ct = default) =>
        (await _view.ExpandAsync(words, hops: 0, ct: ct).ConfigureAwait(false)).Items is [var held, ..] ? Of(held) : null;

    /// <summary>What was said about a topic, best match first, words since corrected or withdrawn included. A read only: it teaches the
    /// memory nothing.</summary>
    /// <param name="topic">What to look for.</param>
    /// <param name="limit">The most sayings to return.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<IReadOnlyList<Saying>> RecallAsync(string topic, int limit = 5, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(topic);
        return [.. (await _view.RecallAsync(new MemoryViewQuery(topic, Limit: limit, Detail: MemoryDetail.Full)
            { Validity = MemoryValidityReading.History }, ct).ConfigureAwait(false)).Items.Select(Of)];
    }

    /// <summary>The words as they were said, then every correction since, oldest first; empty when they were erased.</summary>
    /// <param name="words">The reference of the words to start from.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<IReadOnlyList<Saying>> SinceAsync(MemoryRef words, CancellationToken ct = default)
    {
        var said = new List<Saying>();
        for (MemoryRef? next = words; next is { } at && await ReadAsync(at, ct).ConfigureAwait(false) is { } read;
             next = read.Stands ? null : read.Entry.Validity?.SupersededBy)
            said.Add(read);
        return said;
    }

    private static Saying Of(MemoryViewItem held) => new(held.Item, held.Standing == MemoryStanding.Current);

    // who said it is part of which saying it is: two people may say one sentence in one session. The length keeps two pairs from reading alike.
    private MemoryWrite Write(string words, string by, string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(words);
        ArgumentException.ThrowIfNullOrWhiteSpace(by);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        var telling = $"{by.Length}:{by}:{source}";
        if (telling.Length > MemoryLimits.MaxOccurrenceChars)
            throw new ArgumentException($"Who said it and which telling it was are {by.Length + source.Length} characters together, and "
                + $"{MemoryLimits.MaxOccurrenceChars - telling.Length + by.Length + source.Length} is the most. Nothing was written.", nameof(source));
        return new(TaskKey, Said, words, Metadata: new Dictionary<string, string> { [ByKey] = by, [SourceKey] = source }) { Occurrence = telling };
    }
}
