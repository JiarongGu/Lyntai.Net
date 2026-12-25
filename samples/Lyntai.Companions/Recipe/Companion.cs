using Lyntai.Memory;

namespace Lyntai.Companions;

/// <summary>One companion's own memory of what it made of the shared words. It is a task of its own, which is what keeps one companion
/// apart from another and from a project: no recall, change or forgetting here reaches theirs.
/// <para>Each act names its <c>source</c>: which time of thinking it was, in the application's own ids (a turn, an event). One source is
/// one act of this companion. The same act again returns what is held and writes nothing, so an application may replay its events at
/// every start.</para>
/// <para>Whatever else the companion remembers is ordinary memory under <see cref="TaskKey"/>: <see cref="RememberAsync"/>, or the
/// engine's own calls.</para></summary>
public sealed class Companion
{
    private const string Understood = "understood";
    private const string Lived = "lived";
    private const string BecauseOf = "because-of";
    private const string OnceThought = "once-thought";

    // nothing here is ever confirmed, so any instant ahead reads every understanding
    private static readonly DateTimeOffset Ever = new(9000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly IMemoryEngine _engine;
    private readonly SharedWords _words;
    private readonly IMemoryView _view;

    internal Companion(IMemoryEngine engine, SharedWords words, string task)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(task);
        if (task == words.TaskKey) throw new ArgumentException("A companion's memory is its own; the shared words are kept elsewhere.", nameof(task));
        (_engine, _words, TaskKey, _view) = (engine, words, task, ((IViewableMemory)engine).ViewOf(task));
    }

    /// <summary>The task this companion's memory is kept under.</summary>
    public string TaskKey { get; }

    /// <summary>Keep something the companion lived through, once for each source: an ordinary memory of its own, which an understanding
    /// may name as a reason. The same text and source again writes nothing, where an ordinary write would strengthen it.</summary>
    /// <param name="text">What happened, in the companion's words.</param>
    /// <param name="source">Which happening it was, in the application's own ids; an understanding formed then may share it.</param>
    /// <param name="metadata">The application's own data.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<MemoryRef> RememberAsync(string text, string source, IReadOnlyDictionary<string, string>? metadata = null,
        CancellationToken ct = default)
    {
        Check(text, source);
        return (await ((IOccurrenceMemory)_engine).FindAsync(TaskKey, Lived, text, source, ct).ConfigureAwait(false))?.Reference
            ?? (await _engine.RememberAsync(new MemoryWrite(TaskKey, Lived, text, Metadata: metadata) { Occurrence = source }, ct)
                .ConfigureAwait(false)).Reference;
    }

    /// <summary>Record what the companion made of one saying or of several together. A correction of any one of them brings it up
    /// again; the same conclusion from other words is another understanding.</summary>
    /// <param name="text">The understanding, in the companion's words.</param>
    /// <param name="of">The sayings it rests on, as the companion read them, each with what it took from it; at least one.</param>
    /// <param name="source">Which time of thinking this is. Two understandings from one turn take two sources.</param>
    /// <param name="why">Why the companion made this of them and not something else.</param>
    /// <param name="because">Entries of this companion's own that made it read them so.</param>
    /// <param name="metadata">The application's own data; the key <c>understanding</c> is taken.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The understanding. Told again it is the one held, which may have been given up since
    /// (<see cref="Understanding.Stands"/>); what else the repeat states is not read.</returns>
    /// <exception cref="InvalidOperationException">The source already names another act of this companion.</exception>
    public async Task<Understanding> UnderstandAsync(string text, IEnumerable<Influence> of, string source, string? why = null,
        IEnumerable<MemoryRef>? because = null, IReadOnlyDictionary<string, string>? metadata = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(of);
        Check(text, source);
        if (await SameAsync(text, source, ct).ConfigureAwait(false) is { } held)
            return await TellAsync(held, [], ct).ConfigureAwait(false);
        await RefuseReuseAsync(source, ct).ConfigureAwait(false);
        var written = await _engine.RememberAsync(Write(text, of, new Account(source, why), because, metadata), ct).ConfigureAwait(false);
        return await TraceAsync(written.Reference, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The understanding was not kept.");
    }

    /// <summary>The understandings worth another look: those resting on words that were corrected, withdrawn or erased since the companion
    /// last thought them over; <see cref="Influence.Changed"/> says which words. It goes by the sources each one states, never by
    /// likeness, and changes nothing.</summary>
    /// <param name="ct">Cancellation.</param>
    public async Task<IReadOnlyList<Understanding>> ToReconsiderAsync(CancellationToken ct = default)
    {
        var read = new Dictionary<MemoryRef, IReadOnlyList<Saying>>();
        var found = new List<Understanding>();
        foreach (var entry in await HeldAsync(ct).ConfigureAwait(false))
            foreach (var cited in Citation.Read(entry.Recheck))
                if (Citation.StateOf(await SinceAsync(cited.Words, read, ct).ConfigureAwait(false)) != cited.Considered)
                {
                    found.Add(await TellAsync(entry, read, ct).ConfigureAwait(false));
                    break;
                }
        return found;
    }

    /// <summary>What the companion thinks about a topic now, from a new session or this one: found by what it thought, by what it had
    /// lived through, or by the words themselves, the first ones included. An understanding found by what it once thought is the one it
    /// holds now.</summary>
    /// <param name="topic">What the talk is about.</param>
    /// <param name="limit">The most understandings to return.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<IReadOnlyList<Understanding>> RecallAsync(string topic, int limit = 5, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(topic);
        if (limit <= 0) return [];
        // its own memory learns from being asked; the shared words are only read
        var own = (await _engine.RecallAsync(new MemoryQuery(TaskKey, Query: topic, Limit: limit), ct).ConfigureAwait(false)).Items;
        var said = await _words.RecallAsync(topic, limit, ct).ConfigureAwait(false);
        var held = (await HeldAsync(ct).ConfigureAwait(false))
            .Select(entry => (Entry: entry, Cited: Citation.Read(entry.Recheck), Account: Account.Of(entry))).ToList();
        // turn by turn, so that neither way of finding crowds out the other
        var found = Enumerable.Range(0, Math.Max(own.Count, said.Count)).SelectMany(i => held.Where(h =>
                i < own.Count && (h.Entry.Reference == own[i].Reference || Behind(h.Account).Contains(own[i].Reference.Id)))
            .Concat(held.Where(h => i < said.Count && h.Cited.Any(c => c.Names(said[i].Entry.Reference)))))
            .Select(h => h.Entry).DistinctBy(e => e.Reference).Take(limit).ToList();

        var read = new Dictionary<MemoryRef, IReadOnlyList<Saying>>();
        var told = new List<Understanding>(found.Count);
        foreach (var entry in found) told.Add(await TellAsync(entry, read, ct).ConfigureAwait(false));
        return told;
    }

    /// <summary>The understanding an act left, by the source the act named: formed, changed to, or kept then. An application that cannot
    /// tell whether a turn was finished asks here before it thinks the turn again.</summary>
    /// <param name="source">The source.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>It may have been given up since (<see cref="Understanding.Stands"/>); null when no act named the source.</returns>
    public async Task<Understanding?> FindAsync(string source, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        if ((await HeldAsync(ct).ConfigureAwait(false)).FirstOrDefault(e => Account.Of(e).Sources.Contains(source)) is not { } entry) return null;
        var now = await TellAsync(entry, [], ct).ConfigureAwait(false);
        return now.Before.Prepend(now).FirstOrDefault(u => u.Source == source || u.Kept.Any(k => k.Source == source)) ?? now;
    }

    /// <summary>The way back from an understanding, one the companion has since given up included: the words, what each did, the
    /// reasons, and what it thought before.</summary>
    /// <param name="entry">Its reference, from here or from any recall of this companion's task.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Null when the entry is not one of this companion's understandings.</returns>
    public async Task<Understanding?> TraceAsync(MemoryRef entry, CancellationToken ct = default) =>
        await ReadAsync(entry, ct).ConfigureAwait(false) is { } held && Citation.Read(held.Recheck).Count > 0
            ? await TellAsync(held, [], ct).ConfigureAwait(false) : null;

    /// <summary>Change the companion's mind, in one change: the new understanding rests on what the words say now, and the old one stays
    /// readable with the reason. No other companion's is touched. It needs no correction: a remark remembered later is reason
    /// enough.</summary>
    /// <param name="held">The understanding, as it was read.</param>
    /// <param name="text">What the companion thinks now.</param>
    /// <param name="why">Why it changed.</param>
    /// <param name="source">Which time of thinking this is.</param>
    /// <param name="of">The sayings it rests on now, each with what the companion took from it; null for the ones the old understanding
    /// rested on, as they read now.</param>
    /// <param name="because">Entries of this companion's own that made it think so.</param>
    /// <param name="metadata">The application's own data; the key <c>understanding</c> is taken.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The new understanding, and the same one when this change was already made; null, with nothing changed, when the
    /// understanding changed since it was read.</returns>
    /// <exception cref="InvalidOperationException">The source already names another act of this companion.</exception>
    public async Task<Understanding?> ChangeAsync(Understanding held, string text, string why, string source, IEnumerable<Influence>? of = null,
        IEnumerable<MemoryRef>? because = null, IReadOnlyDictionary<string, string>? metadata = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(held);
        ArgumentException.ThrowIfNullOrWhiteSpace(why);
        Check(text, source);
        if (await SameAsync(text, source, ct).ConfigureAwait(false) is { } made && Account.Of(made).Before == held.Entry.Reference.Id)
            return await TellAsync(made, [], ct).ConfigureAwait(false);
        await RefuseReuseAsync(source, ct).ConfigureAwait(false);
        if (await AsReadAsync(held, ct).ConfigureAwait(false) is not { } now) return null;

        // what the words did to the old understanding is not what they do to this one, so only the words carry over
        var write = Write(text, of ?? held.Influences.Select(i => i with { Effect = null }),
            new Account(source, why, Before: now.Reference.Id, Line: [.. Account.Of(now).Sources]), because, metadata);
        var done = await ((ISupersedingMemory)_engine).SupersedeAsync(new MemorySupersession(
            write with { Links = [new(now.Reference, OnceThought, Symmetric: true), .. write.Links ?? []] },
            [new(now.Reference, now.Revision!)], why), ct).ConfigureAwait(false);
        return done.Successor is { } successor ? await TraceAsync(successor, ct).ConfigureAwait(false) : null;
    }

    /// <summary>Keep an understanding, having seen what became of its words. It stays the entry it was, remembers why, and is not brought
    /// up again until they change once more.</summary>
    /// <param name="held">The understanding, as it was read; a correction it does not show yet still brings it up.</param>
    /// <param name="why">Why the companion still thinks so.</param>
    /// <param name="source">Which time of thinking this is.</param>
    /// <param name="because">Entries of this companion's own that are why it still thinks so.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The understanding, and as it is held now when this decision was already made; null when it changed since it was
    /// read.</returns>
    /// <exception cref="InvalidOperationException">The source already names another act of this companion.</exception>
    public async Task<Understanding?> KeepAsync(Understanding held, string why, string source, IEnumerable<MemoryRef>? because = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(held);
        ArgumentException.ThrowIfNullOrWhiteSpace(why);
        Check(held.Text, source);
        if (await ReadAsync(held.Entry.Reference, ct).ConfigureAwait(false) is not { } entry) return null;
        var account = Account.Of(entry);
        if (account.Kept?.Any(k => k.Source == source) == true) return await TellAsync(entry, [], ct).ConfigureAwait(false);
        await RefuseReuseAsync(source, ct).ConfigureAwait(false);
        if (await AsReadAsync(held, ct).ConfigureAwait(false) is null) return null;

        var seen = held.Influences.Select(i => new Citation(i.Reference, Citation.StateOf(i.Words))).ToList();
        var note = new KeptNote(source, why, [.. seen.Select(s => s.Considered)], Ids(because));
        await _engine.RememberAsync(new MemoryWrite(TaskKey, Understood, held.Text,
            Metadata: (account with { Kept = [.. account.Kept ?? [], note] }).In(entry.Metadata))
        {
            Occurrence = entry.Occurrence, Recheck = Citation.Write(seen), Links = Reasons(because),
        }, ct).ConfigureAwait(false);
        return await TraceAsync(entry.Reference, ct).ConfigureAwait(false) is { Stands: true } kept ? kept : null;
    }

    private static void Check(string text, string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        if (source.Length > MemoryLimits.MaxOccurrenceChars)
            throw new ArgumentException($"A source is at most {MemoryLimits.MaxOccurrenceChars} characters; got {source.Length}.", nameof(source));
    }

    private MemoryWrite Write(string text, IEnumerable<Influence> of, Account account, IEnumerable<MemoryRef>? because,
        IReadOnlyDictionary<string, string>? metadata)
    {
        // words named twice, or two corrected into one, are one influence
        var rests = of.Select(i => (Cited: new Citation(i.Now?.Entry.Reference ?? i.Reference, Citation.StateOf(i.Words)), i.Effect))
            .GroupBy(r => r.Cited.Words, (_, same) => (same.First().Cited, Effect: same.Select(s => s.Effect).FirstOrDefault(e => e is not null))).ToList();
        if (rests.Count == 0)
            throw new ArgumentException("An understanding rests on something that was said; anything else is an ordinary memory of the companion's.", nameof(of));
        var effects = rests.Where(r => r.Effect is not null).ToDictionary(r => r.Cited.Words.Id, r => r.Effect!);
        return new MemoryWrite(TaskKey, Understood, text,
            Metadata: (account with { Effects = effects.Count > 0 ? effects : null, Because = Ids(because) }).In(metadata))
        {
            Occurrence = account.Source, Recheck = Citation.Write(rests.Select(r => r.Cited)), Links = Reasons(because),
        };
    }

    private async Task<MemoryItem?> SameAsync(string text, string source, CancellationToken ct) =>
        await ((IOccurrenceMemory)_engine).FindAsync(TaskKey, Understood, text, source, ct).ConfigureAwait(false);

    // a source used twice is a turn thought again with another result, or two acts under one id: either way neither is quietly dropped
    private async Task RefuseReuseAsync(string source, CancellationToken ct)
    {
        if (await FindAsync(source, ct).ConfigureAwait(false) is { } other)
            throw new InvalidOperationException($"'{source}' already names what this companion made of something: \"{other.Text}\". "
                + $"One source is one act; {nameof(FindAsync)} reads the one it made. Nothing was written.");
    }

    private async Task<IReadOnlyList<MemoryItem>> HeldAsync(CancellationToken ct) =>
        [.. (await ((IConfirmableMemory)_engine).DueAsync(TaskKey, Understood, Ever, int.MaxValue, ct).ConfigureAwait(false))
            .Where(e => Citation.Read(e.Recheck).Count > 0)];

    private async Task<MemoryItem?> ReadAsync(MemoryRef entry, CancellationToken ct) =>
        (await _view.ExpandAsync(entry, hops: 0, ct: ct).ConfigureAwait(false)).Items is [{ Item: var held }, ..] ? held : null;

    private async Task<MemoryItem?> AsReadAsync(Understanding held, CancellationToken ct) =>
        held.Stands && await ReadAsync(held.Entry.Reference, ct).ConfigureAwait(false) is { Revision: { } revision } now
        && revision == held.Entry.Revision ? now : null;

    private async Task<IReadOnlyList<Saying>> SinceAsync(MemoryRef words, Dictionary<MemoryRef, IReadOnlyList<Saying>> read, CancellationToken ct)
    {
        if (!read.TryGetValue(words, out var said)) read[words] = said = await _words.SinceAsync(words, ct).ConfigureAwait(false);
        return said;
    }

    private async Task<Understanding> TellAsync(MemoryItem entry, Dictionary<MemoryRef, IReadOnlyList<Saying>> read, CancellationToken ct)
    {
        var line = new List<MemoryItem> { entry };
        while (Account.Of(line[^1]).Before is { } id
               && await ReadAsync(new(entry.Reference.Engine, id), ct).ConfigureAwait(false) is { } earlier) line.Add(earlier);
        IReadOnlyList<Understanding> told = [];
        for (var i = line.Count - 1; i >= 0; i--) told = [await OneAsync(line[i], told, read, ct).ConfigureAwait(false), .. told];
        return told[0];
    }

    private async Task<Understanding> OneAsync(MemoryItem entry, IReadOnlyList<Understanding> before,
        Dictionary<MemoryRef, IReadOnlyList<Saying>> read, CancellationToken ct)
    {
        var account = Account.Of(entry);
        var influences = new List<Influence>();
        foreach (var cited in Citation.Read(entry.Recheck))
        {
            var words = await SinceAsync(cited.Words, read, ct).ConfigureAwait(false);
            influences.Add(new Influence(cited.Words, words, account.Effects?.GetValueOrDefault(cited.Words.Id))
                { Changed = Citation.StateOf(words) != cited.Considered });
        }
        var kept = new List<Kept>();
        foreach (var note in account.Kept ?? [])
            kept.Add(new Kept(note.Source, note.Why, [.. influences.Zip(note.Seen, (i, seen) => Citation.Seen(i.Words, seen)).OfType<Saying>()],
                await OwnAsync(note.Because, entry, ct).ConfigureAwait(false)));
        return new Understanding(entry, account.Source, influences, account.Why, await OwnAsync(account.Because, entry, ct).ConfigureAwait(false),
            kept, before);
    }

    private async Task<IReadOnlyList<MemoryItem>> OwnAsync(IReadOnlyList<string>? ids, MemoryItem of, CancellationToken ct)
    {
        var own = new List<MemoryItem>();
        foreach (var id in ids ?? [])
            if (await ReadAsync(new(of.Reference.Engine, id), ct).ConfigureAwait(false) is { } entry) own.Add(entry);
        return own;
    }

    private static IEnumerable<string> Behind(Account account) => (account.Because ?? []).Concat((account.Kept ?? []).SelectMany(k => k.Because ?? []));

    private static IReadOnlyList<string>? Ids(IEnumerable<MemoryRef>? because) => because?.Select(b => b.Id).Distinct().ToList() is { Count: > 0 } ids ? ids : null;

    // the links let an ordinary recall walk from one to the other; what the companion tells of itself is read from its account
    private static List<MemoryDeclaredLink> Reasons(IEnumerable<MemoryRef>? because) =>
        [.. (because ?? []).Distinct().Select(b => new MemoryDeclaredLink(b, BecauseOf, Symmetric: true))];
}
