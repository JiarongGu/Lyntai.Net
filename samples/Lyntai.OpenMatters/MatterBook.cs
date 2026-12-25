using Lyntai.Memory;

namespace Lyntai.OpenMatters;

/// <summary>What is still unsettled, kept in an engine's own memory and read back without a question. A matter is an ordinary entry
/// whose claim is "this is not settled yet": it is open because someone said so, and it ends when someone says it is over.
/// <para>Nothing here infers. How strongly an entry was felt, how often it was recalled and how old it is neither open a matter,
/// order one nor settle one.</para>
/// <para>Words are never a matter's identity. Each time one is opened is an occurrence of its own (<see cref="MemoryWrite.Occurrence"/>),
/// apart from whatever else says the same: another matter, an earlier time it was open, or an entry another part of the host
/// wrote.</para></summary>
public sealed class MatterBook
{
    // later than any stamp, so every open matter is before it
    private static readonly DateTimeOffset Ever = new(9000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    // before a matter's occurrence, so an entry the host wrote for the same message in the same words is not the matter
    private const string Opened = "open-matter/";

    private readonly IMemoryEngine _engine;
    private readonly IConfirmableMemory _due;
    private readonly Func<DateTimeOffset> _clock;
    private readonly SemaphoreSlim _writing = new(1, 1);   // two tellings at once would each find nothing open

    /// <param name="engine">The memory the matters live in: a graph engine, or a blend holding one.</param>
    /// <param name="clock">Decides what day it is; null is the machine's.</param>
    /// <exception cref="NotSupportedException">The engine cannot hold a re-check or an occurrence, end an entry, replace one in a
    /// single change or read one back.</exception>
    public MatterBook(IMemoryEngine engine, Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(engine);
        if (engine is not IConfirmableMemory due || engine is not IEndableMemory || engine is not IExpandableMemory
            || engine is not IOccurrenceMemory { HoldsOccurrences: true } || engine is not IViewableMemory { HoldsView: true }
            || engine is not ISupersedingMemory { HoldsSupersession: true })
            throw new NotSupportedException($"Memory engine '{engine.Name}' cannot hold an open matter; use a graph engine.");
        (_engine, _due, _clock) = (engine, due, clock ?? (() => DateTimeOffset.UtcNow));
    }

    /// <summary>Record that something is unsettled. Write the event itself as its own entry and link the two through
    /// <see cref="MemoryWrite.Links"/>: an event stays true after the matter it left is settled.
    /// <para>Said again while it is open it is the same matter: the metadata given now replaces the last, and its day stays unless a new
    /// one is given. The same words are another matter where each names what it came from, in links of the same kind, and this names
    /// something the open one does not have; words alone reach the one raised last, or else opened last. One that was settled can be
    /// opened again as often as it returns.</para>
    /// <para>A host that knows which telling this is states it as <see cref="MemoryWrite.Occurrence"/>, and that alone decides: the
    /// same one is the same matter, any other is another.</para></summary>
    /// <param name="matter">What is unsettled, kept exactly as given. Its re-check is this book's.</param>
    /// <param name="from">The day before which it should not be raised; an ordinary recall finds it all along.</param>
    /// <param name="ct">Cancellation.</param>
    /// <exception cref="InvalidOperationException">The occurrence it states is a matter already over, or it does not read as open once
    /// written: its own valid time says it is not current, or it was settled meanwhile.</exception>
    public async Task<OpenMatter> OpenAsync(MemoryWrite matter, DateTimeOffset? from = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(matter);
        ArgumentException.ThrowIfNullOrWhiteSpace(matter.Content, nameof(matter));
        var stated = matter.Occurrence is { } telling ? Opened + telling : null;
        await _writing.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var open = (await ReadAsync(matter.TaskKey, matter.Scope, Ever, ct).ConfigureAwait(false)).Where(m => m.Text == matter.Content).ToList();
            var same = stated is null ? await SameAsync(open, matter, ct).ConfigureAwait(false)
                : open.FirstOrDefault(m => m.Item.Occurrence == stated);
            // asked before writing: a repeat would land on the matter that ended and change what it says of itself
            if (stated is not null && same is null && await ((IOccurrenceMemory)_engine)
                    .FindAsync(matter.TaskKey, matter.Scope, matter.Content, stated, ct).ConfigureAwait(false) is not null)
                throw new InvalidOperationException($"The matter told as '{matter.Occurrence}' is over. Told again it is a new occurrence.");

            var written = await _engine.RememberAsync(matter with
            {
                Occurrence = same?.Item.Occurrence ?? stated ?? Opened + Guid.NewGuid().ToString("N"),
                Recheck = MatterMark.Write(from ?? same?.From),
            }, ct).ConfigureAwait(false);
            // read back rather than assumed: a write can succeed and open nothing
            var held = (await ViewOf(matter.TaskKey).ExpandAsync(written.Reference, hops: 0, ct: ct).ConfigureAwait(false)).Items;
            return held is [{ Standing: MemoryStanding.Current } entry] && MatterMark.Read(entry.Item) is { } opened
                ? opened
                : throw new InvalidOperationException(
                    "The matter was written and does not read as open: its own valid time says it is not current, or it was settled meanwhile.");
        }
        finally { _writing.Release(); }
    }

    /// <summary>Everything open, a matter waiting for its day included. Reads without changing anything.</summary>
    public async Task<IReadOnlyList<OpenMatter>> AllAsync(string taskKey, string? scope, CancellationToken ct = default) =>
        await ReadAsync(taskKey, scope, Ever, ct).ConfigureAwait(false);

    /// <summary>What to bring to a new session: open, its day come, and not raised within <paramref name="quiet"/>. Matters never raised
    /// come first, those whose day has come before the rest; then the ones left longest. Reading raises nothing.</summary>
    /// <param name="taskKey">Whose memory.</param>
    /// <param name="scope">The scope, or null for all of the task's.</param>
    /// <param name="quiet">How long a raised matter is left alone. The host's choice: the recipe has no default to offer.</param>
    /// <param name="limit">The most to bring.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<IReadOnlyList<OpenMatter>> ToRaiseAsync(string taskKey, string? scope, TimeSpan quiet, int limit,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(quiet, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        var now = _clock();
        return [.. (await ReadAsync(taskKey, scope, now - quiet, ct).ConfigureAwait(false))
            .Where(m => m.From is null || m.From <= now)
            .OrderBy(m => m.LastRaised is not null)
            .ThenBy(m => m.LastRaised ?? m.From ?? DateTimeOffset.MaxValue)   // stable, so the rest keep the order they were written in
            .Take(limit)];
    }

    /// <summary>Record that a matter was raised and is still open, which starts its quiet time.</summary>
    /// <returns>The matter as it now stands, to settle it by later; null when it was settled, rewritten or raised since it was read.</returns>
    public async Task<OpenMatter?> RaisedAsync(string taskKey, OpenMatter matter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(matter);
        var at = _clock();
        var result = await _due.ConfirmAsync(taskKey, matter.Item.Reference, MemoryCheckOutcome.Held, at,
            expectedRevision: matter.Item.Revision, ct: ct).ConfigureAwait(false);
        return result.Outcome switch
        {
            MemoryConfirmOutcome.Stamped => matter with { Item = matter.Item with { ConfirmedAt = at, Revision = result.Revision } },
            MemoryConfirmOutcome.Unchanged => matter with { Item = matter.Item with { Revision = result.Revision } },
            _ => null,
        };
    }

    /// <summary>Settle a matter by what came of it: the outcome is stored and the matter ended in one change, so an ordinary recall
    /// returns how it ended and never that it is open. An entry that already says what the outcome says is left as it is, unless the
    /// outcome states that entry's own <see cref="MemoryWrite.Occurrence"/>.</summary>
    /// <param name="matter">The matter, as it was last read.</param>
    /// <param name="outcome">What came of it, in the matter's own task.</param>
    /// <param name="reason">Why it ended, kept on the ended matter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>False, with nothing stored, when the matter was settled, rewritten or raised since it was read.</returns>
    public async Task<bool> SettleAsync(OpenMatter matter, MemoryWrite outcome, string reason = "settled", CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(matter);
        ArgumentNullException.ThrowIfNull(outcome);
        ArgumentException.ThrowIfNullOrWhiteSpace(outcome.Content, nameof(outcome));
        await _writing.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // asked first, because the engine throws, rather than answers, for a matter another outcome already settled
            if (matter.Item.Revision is not { } revision || await ViewOf(outcome.TaskKey).RevisionOfAsync(matter.Item.Reference, ct)
                    .ConfigureAwait(false) != revision) return false;
            var written = outcome with
            {
                Occurrence = outcome.Occurrence ?? Guid.NewGuid().ToString("N"),
                // linked both ways, so the event a matter came from still leads to how it ended
                Links = [.. outcome.Links ?? [], new(matter.Item.Reference, "settles", Symmetric: true)],
            };
            return (await ((ISupersedingMemory)_engine).SupersedeAsync(new MemorySupersession(written,
                [new(matter.Item.Reference, revision)], reason), ct).ConfigureAwait(false)).Applied;
        }
        finally { _writing.Release(); }
    }

    /// <summary>Let a matter go with a reason and no outcome to remember.</summary>
    /// <returns>False when it was settled, rewritten or raised since it was read.</returns>
    public async Task<bool> DropAsync(string taskKey, OpenMatter matter, string reason, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(matter);
        return (await ((IEndableMemory)_engine).EndAsync(taskKey, matter.Item.Reference,
            new MemoryEnding(reason) { ExpectedRevision = matter.Item.Revision }, ct).ConfigureAwait(false)).Outcome == MemoryEndOutcome.Ended;
    }

    /// <summary>The matters as a block for a session's first prompt, a line each; empty for none.</summary>
    /// <param name="matters">What <see cref="ToRaiseAsync"/> returned.</param>
    /// <param name="heading">What the reader is told about them.</param>
    public static string Render(IReadOnlyList<OpenMatter> matters,
        string heading = "## Still unsettled, as they were told to you. Bring one up only where it fits") =>
        // one section whatever each entry's grade: an open matter is a thing to ask about, not an exact fact
        MemoryComposition.Render("", [.. matters.Select(m => m.Item with { Headline = m.Text, Grade = MemoryGrade.Associative })],
            new MemoryCompositionOptions { AssociativeHeading = heading });

    // Which open matter in these words a telling without an occurrence repeats. The open ones come in the due read's order, never
    // raised first, so the last is the one raised or opened last.
    private async Task<OpenMatter?> SameAsync(List<OpenMatter> open, MemoryWrite matter, CancellationToken ct)
    {
        if (matter.Links is not { Count: > 0 } sources) return open.LastOrDefault();
        OpenMatter? unsourced = null;
        foreach (var candidate in Enumerable.Reverse(open))
        {
            var held = new HashSet<(MemoryRef To, string Kind)>();
            foreach (var kind in sources.Select(s => s.Kind).Distinct())   // one at a time: an expansion names one link to each neighbour
                held.UnionWith((await ((IExpandableMemory)_engine).ExpandAsync(new MemoryExpansion(candidate.Item.Reference)
                {
                    TaskKey = matter.TaskKey, IncludedKinds = [kind], Validity = MemoryValidityReading.History, CharBudget = int.MaxValue, Chosen = false,
                }, ct).ConfigureAwait(false)).Items.Skip(1).Select(i => (i.Reference, kind)));
            if (sources.All(s => held.Contains((s.To, s.Kind)))) return candidate;
            if (held.Count == 0) unsourced ??= candidate;   // told without its source, so this telling can name it
        }
        return unsourced;
    }

    private IMemoryView ViewOf(string taskKey) => ((IViewableMemory)_engine).ViewOf(taskKey);

    // the due read filters nothing of ours, so every live entry with a re-check is read and the others are passed over
    private async Task<IReadOnlyList<OpenMatter>> ReadAsync(string taskKey, string? scope, DateTimeOffset raisedBefore, CancellationToken ct) =>
        [.. (await _due.DueAsync(taskKey, scope, raisedBefore, int.MaxValue, ct).ConfigureAwait(false))
            .Select(MatterMark.Read).OfType<OpenMatter>()];
}
