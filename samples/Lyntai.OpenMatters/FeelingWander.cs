using System.Globalization;
using Lyntai.Memory;
using Lyntai.Memory.Seeding;
using Lyntai.Memory.Traversal;

namespace Lyntai.OpenMatters;

/// <summary>How somebody felt about one thing and how that changed, kept as ordinary entries of an engine and found again by topic
/// through the engine's own walk. Nothing here ranks or selects by feeling: a flat remark about something long over is reached as an
/// anxious one is.</summary>
public sealed class FeelingWander
{
    /// <summary>The lens <see cref="AboutAsync"/> and <see cref="FromAsync"/> walk through. Any read that takes a lens name may use it.</summary>
    public const string Lens = "feeling-wander";

    /// <summary>The metadata key naming what a moment belongs to, unless the host threads its entries by another.</summary>
    public const string DefaultThreadKey = "thread";

    /// <summary>What the engine must be given: <c>UseGraph(lenses: FeelingWander.Lenses)</c>. It is <see cref="MemoryLenses.Wander"/>
    /// without the edges nobody stated, those between entries merely written next to each other or once recalled together. Matches
    /// are ordered as <see cref="MemoryLenses.Lookup"/> orders them, and reading through it changes nothing.</summary>
    public static IReadOnlyDictionary<string, MemoryLens> Lenses { get; } = new Dictionary<string, MemoryLens>(StringComparer.Ordinal)
    {
        [Lens] = new()
        {
            Seeds = s => s.Kind is MemorySeedKind.Lexical or MemorySeedKind.Semantic,
            Ranking = MemoryLenses.Lookup,   // by the match alone: what is looked back on is old, and freshness would outrank it
            Traversal = new KindWeightedTraversal(new Dictionary<string, double>
            {
                [MemoryEdgeKinds.Resembles] = 0, [MemoryEdgeKinds.Precedes] = 0, [MemoryEdgeKinds.Follows] = 0,
                [MemoryEdgeKinds.RecalledWith] = 0,
            }),
            RecallHops = 0,
            Learning = MemoryLearning.None,
        },
    };

    private const string AtKey = "moment.at", SourceKey = "moment.source", FeltKey = "moment.felt";

    private readonly IMemoryEngine _engine;
    private readonly string _threadKey;

    /// <param name="engine">The memory, a graph engine holding <see cref="Lenses"/> or a blend holding one.</param>
    /// <param name="threadKey">The metadata key whose value says what an entry belongs to: the one its thread linking reads
    /// (<c>AddMemoryThreadLinking</c>), or any other where a lens of the host's own leads through other links.</param>
    public FeelingWander(IMemoryEngine engine, string threadKey = DefaultThreadKey)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentException.ThrowIfNullOrWhiteSpace(threadKey);
        (_engine, _threadKey) = (engine, threadKey);
    }

    /// <summary>Keep what somebody said about something. The entry's text is those words and nothing else; the thread, the time, the
    /// source and what was felt are notes beside them.
    /// <para>The same words said at another instant, in another source or about another thread are another moment, and a call repeated
    /// with the same four is the one already kept, its notes replaced by those given now.</para>
    /// <para>What one moment brings back of another is <see cref="MemoryWrite.Links"/>, under a kind of the host's own.</para></summary>
    /// <param name="words">What was said, exactly. It states no valid time and replaces nothing: a feeling that has passed was still
    /// felt, and an ended entry leaves an ordinary recall. A <see cref="MemoryWrite.Occurrence"/> stated here decides alone which
    /// moment this is, so a time, a source or a thread got wrong can be put right under the same key.</param>
    /// <param name="thread">What it belongs to. Moments of one thread are linked in the order they are written.</param>
    /// <param name="at">When it was said, in the speaker's own offset, which a rendered line shows. The instant is what tells moments
    /// apart.</param>
    /// <param name="source">Where it was said: whatever the host can open again.</param>
    /// <param name="felt">How it seemed to the host, where the words do not show it. Shown beside them, never searched.</param>
    /// <param name="ct">Cancellation.</param>
    public Task<MemoryWriteResult> KeepAsync(MemoryWrite words, string thread, DateTimeOffset at, string source, string? felt = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(words);
        ArgumentException.ThrowIfNullOrWhiteSpace(words.Content, nameof(words));
        ArgumentException.ThrowIfNullOrWhiteSpace(thread);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        if (words.StatesValidity)
            throw new ArgumentException("A moment states no valid time and supersedes nothing: ending it would hide what was said.", nameof(words));

        var kept = new Dictionary<string, string>(words.Metadata ?? new Dictionary<string, string>())
        {
            [_threadKey] = thread, [AtKey] = at.ToString("O", CultureInfo.InvariantCulture), [SourceKey] = source,
        };
        if (!string.IsNullOrWhiteSpace(felt)) kept[FeltKey] = felt;
        return _engine.RememberAsync(words with { Metadata = kept, Occurrence = words.Occurrence ?? Key(thread, at, source) }, ct);
    }

    /// <summary>What was said about a topic and what it leads to, each thread oldest first and the best match's thread before the others.
    /// Entries that do not say when, such as those a host threaded before it kept moments, open their thread in the order written.
    /// Without a vector channel at least one moment has to hold a word of the topic, and none that does gives an empty list; with one
    /// something is always nearest, so judge how near it is.</summary>
    /// <param name="topic">Whose memory and what about. Its <see cref="MemoryQuery.Limit"/> is how many matches the walk starts from.</param>
    /// <param name="maxItems">The most to return, matches included. A longer thread is cut to what lies nearest them.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<IReadOnlyList<WanderMoment>> AboutAsync(MemoryQuery topic, int maxItems, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(topic);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxItems);
        return InOrder(await HeldAsync(_engine, topic, maxItems, ct).ConfigureAwait(false));
    }

    /// <summary>What one entry belongs to and leads to, opened by its reference with nothing searched for: any entry a recall or a walk
    /// brought up, through whatever lens. Its own thread comes first, oldest first, then what is linked to that, ordered and read as
    /// <see cref="AboutAsync"/> does. Its thread is the entries holding the same value under the thread key, and the lens held as
    /// <see cref="Lens"/> alone says which links are followed, in the thread as past it. Through <see cref="Lenses"/> what was merely
    /// written next to it is not, so an entry in no thread and linked to nothing comes back alone. An entry the task does not hold, or
    /// one kept where nothing can be opened, gives an empty list.</summary>
    /// <param name="reference">The entry: <see cref="MemoryItem.Reference"/>, or the one a write returned.</param>
    /// <param name="taskKey">Whose memory. An entry of another task is not opened.</param>
    /// <param name="maxItems">The most to return, the entry included. Its own thread is taken first, a longer one cut to what lies
    /// nearest the entry, and what is linked to it has the places left.</param>
    /// <param name="ct">Cancellation.</param>
    /// <exception cref="KeyNotFoundException">The reference names another engine.</exception>
    /// <exception cref="NotSupportedException">The engine cannot open an entry by its reference.</exception>
    public async Task<IReadOnlyList<WanderMoment>> FromAsync(MemoryRef reference, string taskKey, int maxItems, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskKey);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxItems);
        if (_engine is not IExpandableMemory graph)
            throw new NotSupportedException($"Memory engine '{_engine.Name}' cannot open an entry by its reference; give the recipe a graph engine, or a blend holding one.");

        Task<IReadOnlyList<MemoryItem>> From(Func<MemoryQuery, CancellationToken, Task<MemoryRecall>> start, Func<MemoryItem, bool>? within) =>
            HeldAsync(new StartingAt(_engine, graph, start, within), new MemoryQuery(taskKey), maxItems, ct);

        string? own = null;
        async Task<MemoryRecall> OpenAsync(MemoryQuery query, CancellationToken stop)
        {
            var opened = await graph.ExpandAsync(new MemoryExpansion(reference)
                { TaskKey = query.TaskKey, Hops = 0, Detail = query.Detail, Lens = query.Lens, Chosen = false }, stop).ConfigureAwait(false);
            own = opened.Items.Select(Read).FirstOrDefault()?.Thread;
            return opened;
        }

        // its own thread alone before anything linked to it: under the bound, another thread would take the places of its ends.
        // The key says what the thread is; which links lead through it stays the lens's to say
        var thread = await From(OpenAsync, item => !string.IsNullOrEmpty(own) && Read(item).Thread == own).ConfigureAwait(false);
        return InOrder(thread.Count == maxItems
            ? thread
            : await From((_, _) => Task.FromResult(new MemoryRecall(thread, MemorySources.Graph)), null).ConfigureAwait(false));
    }

    private static async Task<IReadOnlyList<MemoryItem>> HeldAsync(IMemoryEngine engine, MemoryQuery query, int maxItems, CancellationToken ct)
    {
        // every arrival is followed, so a thread is not lost for having matched fourth
        var walk = new MemoryWalkOptions { Lens = Lens, MaxItems = maxItems, SeedsPerStep = maxItems };
        IReadOnlyList<MemoryItem> held = [];
        await foreach (var step in engine.WalkAsync(query with { Detail = MemoryDetail.Full }, walk, ct).ConfigureAwait(false))
            held = step.Items;
        return held;
    }

    private IReadOnlyList<WanderMoment> InOrder(IReadOnlyList<MemoryItem> held) =>
        [.. held.Select(Read)
            .GroupBy(m => m.Thread ?? m.Item.Reference.ToString())   // in the order each was first reached
            .SelectMany(thread => thread.OrderBy(m => m.At).ThenBy(Written))];

    /// <summary>The same engine with entries already known in place of a search, so its own walk can start from them; past
    /// nothing <paramref name="within"/> refuses, where given.</summary>
    private sealed class StartingAt(IMemoryEngine engine, IExpandableMemory graph,
        Func<MemoryQuery, CancellationToken, Task<MemoryRecall>> start, Func<MemoryItem, bool>? within) : IMemoryEngine, IExpandableMemory
    {
        public string Name => engine.Name;
        public MemoryGrades Supported => engine.Supported;
        public Task<MemoryWriteResult> RememberAsync(MemoryWrite write, CancellationToken ct = default) => engine.RememberAsync(write, ct);
        public Task<MemoryRecall> RecallAsync(MemoryQuery query, CancellationToken ct = default) => start(query, ct);
        public async Task<MemoryRecall> ExpandAsync(MemoryExpansion expansion, CancellationToken ct = default)
        {
            if (within is null) return await graph.ExpandAsync(expansion, ct).ConfigureAwait(false);
            // what is refused here must not have used up the engine's own budget first; the walk's bound still holds
            var near = await graph.ExpandAsync(expansion with { CharBudget = int.MaxValue }, ct).ConfigureAwait(false);
            return near with { Items = [.. near.Items.Where(within)] };
        }
    }

    // a graph engine numbers its entries as they are written, the one order an entry that does not say when has
    private static long Written(WanderMoment moment) =>
        long.TryParse(moment.Item.Reference.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0;

    /// <summary>Read an entry any recall returned. Ask that recall for <see cref="MemoryDetail.Full"/>, or a long one comes shortened.</summary>
    /// <param name="item">The entry.</param>
    public WanderMoment Read(MemoryItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        string? Of(string key) => item.Metadata?.GetValueOrDefault(key);
        DateTimeOffset? at = DateTimeOffset.TryParseExact(Of(AtKey), "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind,
            out var said) ? said : null;
        return new WanderMoment(item, item.Content ?? item.Headline, at, Of(_threadKey), Of(SourceKey), Of(FeltKey));
    }

    /// <summary>The moments as a block for a prompt, a line each with its day and where it was said; empty for none. Nothing is cut:
    /// a block that loses its last lines would leave an old feeling looking like the latest. Two alike to the second are one line.</summary>
    /// <param name="moments">What <see cref="AboutAsync"/> or <see cref="FromAsync"/> returned.</param>
    /// <param name="heading">What the reader is told about them.</param>
    public static string Render(IReadOnlyList<WanderMoment> moments,
        string heading = "## How it was, as said on each day, one thread at a time and oldest first. It does not say how they feel now") =>
        MemoryComposition.Render("", [.. moments.Select(m => m.Item with { Headline = Line(m), Grade = MemoryGrade.Associative })],
            new MemoryCompositionOptions { AssociativeHeading = heading, Budget = int.MaxValue });

    private static string Line(WanderMoment moment)
    {
        var notes = string.Join("; ", new[] { moment.Thread, moment.Felt, moment.Source }.Where(n => !string.IsNullOrWhiteSpace(n)));
        return (moment.At is { } at ? Day(at) : "") + moment.Words + (notes.Length == 0 ? "" : $" ({notes})");
    }

    // seconds only where there are some: a block drops a line it already holds, and two moments of one minute are two lines
    private static string Day(DateTimeOffset at) =>
        at.ToString(at.Second == 0 ? "yyyy-MM-dd HH:mm " : "yyyy-MM-dd HH:mm:ss ", CultureInfo.InvariantCulture);

    // hashed, so a source or a thread of any length fits the bound on a key; the length says where the source ends
    private static string Key(string thread, DateTimeOffset at, string source) =>
        MemoryContentKey.Of(FormattableString.Invariant($"{at.UtcTicks}:{source.Length}:{source}{thread}"));
}
