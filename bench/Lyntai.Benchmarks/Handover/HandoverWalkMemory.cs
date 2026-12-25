using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Lyntai.Dreaming;
using Lyntai.Memory;
using Lyntai.Memory.Linking;
using Lyntai.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Lyntai.Benchmarks;

/// <summary>What one read gave, in the order to show it.</summary>
/// <param name="Before">Whether the record goes on before the first of them.</param>
/// <param name="After">Whether it goes on after the last.</param>
internal sealed record HandoverSight(IReadOnlyList<MemoryItem> Items, bool Before = false, bool After = false);

/// <summary>The walk's memory: every matter's entries in one graph engine over a SQLite file, threaded by the record each was written in,
/// and the three reads a newcomer chooses from. None of them teaches the engine, so no question changes what the next one finds.</summary>
internal sealed class HandoverWalkMemory : IDisposable
{
    internal const string RecordKey = "record";

    /// <summary>The most entries one retrace shows. A longer record is cut to what lies nearest the entry, and says so.</summary>
    internal const int RetraceItems = 12;

    /// <summary>What a retrace follows: the links the engine wrote between neighbours of one record, and nothing that merely stands beside.</summary>
    private static readonly string[] AlongTheRecord = [MemoryEdgeKinds.PrecedesInThread, MemoryEdgeKinds.FollowsInThread];

    private readonly ServiceProvider _host;
    private readonly string _path;
    private readonly bool _keep;
    private readonly Dictionary<string, string> _ids = [];   // the engine's id for an entry, to the corpus's
    private readonly Dictionary<string, MemoryRef> _dreamt = [];   // a corpus id, to the node a dream's reading holds it in
    private (DreamGraph Graph, ServiceProvider Host, string Path)? _dream;

    private HandoverWalkMemory(string path, bool keep, Action<LyntaiBuilder>? add)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        (_path, _keep, _host) = (path, keep, Host(path, add));
    }

    internal double WriteMilliseconds { get; private set; }

    private IMemoryEngine Engine => _host.GetRequiredService<IMemoryEngineFactory>().Get("work/graph");

    private static ServiceProvider Host(string path, Action<LyntaiBuilder>? add)
    {
        var services = new ServiceCollection();
        services.AddLyntai(b =>
        {
            b.UseSqliteStorage(path).AddMemoryEngine("work", e => e.UseGraph()).AddDreaming()
                .AddMemoryThreadLinking(new ThreadLinkingOptions { Key = RecordKey });
            add?.Invoke(b);
        });
        return services.BuildServiceProvider();
    }

    /// <summary>Remembers every entry in the order it was written, each as its own happening.</summary>
    /// <param name="keep">Whether the file outlives this object, as a dream's must.</param>
    internal static async Task<HandoverWalkMemory> WriteAsync(string path, HandoverWalkCorpus corpus, bool keep = false, Action<LyntaiBuilder>? add = null)
    {
        if (File.Exists(path)) throw new InvalidOperationException($"{path} already holds a memory.");
        var made = new HandoverWalkMemory(path, keep, add);
        try
        {
            var clock = Stopwatch.StartNew();
            foreach (var note in corpus.Notes)
            {
                var began = clock.Elapsed;
                var written = await made.Engine.RememberAsync(new(HandoverPackets.TaskKey, HandoverPackets.Scope, note.Entry,
                    Metadata: new Dictionary<string, string> { [RecordKey] = note.Record }) { Occurrence = note.Id });
                if (!made._ids.TryAdd(written.Reference.Id, note.Id)) throw new InvalidDataException($"{note.Id} was remembered as another entry.");
                // the engine reads a pause of five seconds as the end of a burst, and would age this store unlike the others
                if ((clock.Elapsed - began).TotalSeconds > 4.5) throw new InvalidOperationException("A write took over 4.5 s. Run again.");
            }
            made.WriteMilliseconds = clock.Elapsed.TotalMilliseconds;
            return made;
        }
        catch
        {
            made.Dispose();
            throw;
        }
    }

    /// <summary>Dreams once over the entries and publishes it whole into this memory's own journal.</summary>
    internal async Task<(long Book, DreamGeneration Dreamt, double Milliseconds)> DreamAsync()
    {
        var journal = _host.GetRequiredService<DreamJournal>();
        var book = await journal.CreateAsync(new(HandoverPackets.TaskKey, HandoverPackets.Scope, GraphEngine: Engine.Name));
        var clock = Stopwatch.StartNew();
        var plan = await journal.DreamAsync(book, HandoverPackets.Dreaming);
        var spent = clock.Elapsed.TotalMilliseconds;
        if (plan.After.SkippedSources != 0 || plan.After.Calls.Any(c => c.Status != DreamCallStatus.Readable))
            throw new InvalidDataException($"An incomplete dream: {plan.After.SkippedSources} entries unread, calls " +
                string.Join(", ", plan.After.Calls.Select(c => $"{c.Status} {c.Issue}")));
        if (!plan.After.Changes.IsEmpty && !await journal.ApplyAsync(plan)) throw new InvalidDataException("The dream was not applied.");
        return (book, plan.After, spent);
    }

    /// <summary>Opens a kept memory to be read through the dream its journal holds.</summary>
    internal static async Task<HandoverWalkMemory> OpenDreamtAsync(string path, HandoverWalkCorpus corpus, long book)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("The dreamt memory is gone.", path);
        var made = new HandoverWalkMemory(path, keep: true, null);
        try
        {
            var snapshot = await made._host.GetRequiredService<DreamJournal>().ReadAsync(book);
            var store = (IPortableMemoryGraphStore)made._host.GetRequiredService<IMemoryGraphStore>();
            foreach (var node in (await store.ExportAsync(made.Engine.Name, HandoverPackets.TaskKey, HandoverPackets.Scope)).Nodes)
                made._ids[node.Id.ToString(CultureInfo.InvariantCulture)] = node.Occurrence ?? throw new InvalidDataException("An entry lost its key.");
            if (!made._ids.Values.ToHashSet().SetEquals(corpus.ById.Keys)) throw new InvalidDataException($"{path} holds another corpus.");
            var apart = $"{path}.{Guid.NewGuid():N}.read.db";   // apart, so its extra entries move no term statistic of the originals
            var host = Host(apart, null);
            var reading = (IPortableMemoryGraphStore)host.GetRequiredService<IMemoryGraphStore>();
            var graph = await snapshot.BuildAsync(DreamReading.Both, reading);
            made._dream = (graph, host, apart);
            foreach (var node in (await reading.ExportAsync(graph.Index.Name, HandoverPackets.TaskKey, HandoverPackets.Scope)).Nodes)
                if (node.Metadata?.ContainsKey("dream.kind") != true)
                    foreach (var id in made.Sources(node.Metadata!)) made._dreamt[id] = new(graph.Index.Name, node.Id.ToString(CultureInfo.InvariantCulture));
            return made._dreamt.Count == corpus.Notes.Count ? made : throw new InvalidDataException("The dream's reading lost an entry.");
        }
        catch
        {
            made.Dispose();
            throw;
        }
    }

    /// <summary>The corpus entries an item stands for: itself, or in a dream every original that says the same or that it was condensed from.</summary>
    internal IReadOnlyList<string> Originals(MemoryItem item) =>
        item.Reference.Engine == Engine.Name ? [_ids[item.Reference.Id]] : Sources(item.Metadata!);

    private string[] Sources(IReadOnlyDictionary<string, string> metadata) =>
        [.. JsonSerializer.Deserialize<string[]>(metadata["sources"])!.Select(k => _ids[k["graph/".Length..]])];

    internal static bool Refined(MemoryItem item) => item.Metadata?.ContainsKey("dream.kind") == true;

    /// <summary>What a search gave. The engine answers a fault as it answers finding nothing, so an empty page is taken for one only while
    /// the store still gives its latest entries.</summary>
    private async Task<HandoverSight> FoundAsync(IReadOnlyList<MemoryItem> items)
    {
        if (items.Count == 0) Ran(_dream is { } dream ? (await dream.Graph.RecallAsync(Query(null))).Original : await Engine.RecallAsync(Query(null)));
        return new(items);
    }

    private static MemoryQuery Query(string? words) =>
        new(HandoverPackets.TaskKey, HandoverPackets.Scope, words, HandoverPackets.Page, HandoverPackets.PageCharacters, Detail: MemoryDetail.Full)
            { Lens = MemoryLenses.Wander };

    private MemoryExpansion Opening(MemoryRef entry) =>
        new(entry) { TaskKey = HandoverPackets.TaskKey, Hops = 1, Detail = MemoryDetail.Full, Lens = MemoryLenses.Wander, Chosen = false };

    /// <summary>The closest matches, through the lens that changes nothing.</summary>
    internal async Task<HandoverSight> LookupAsync(string words)
    {
        var query = Query(words) with { Lens = MemoryLenses.Lookup };
        return await FoundAsync(_dream is { } dream ? (await dream.Graph.RecallAsync(query)).Items : (await Engine.RecallAsync(query)).Items);
    }

    /// <summary>The walk a packet is made from, in the reader's own words: matches, then one step out from the first of them.</summary>
    internal async Task<HandoverSight> WanderAsync(string words)
    {
        IReadOnlyList<MemoryItem> held = [];
        if (_dream is { } dream)
            await foreach (var step in dream.Graph.WalkAsync(Query(words), HandoverPackets.Walk))
            {
                held = [.. step.Items, .. step.Additions];
                if (step.Original.Number == HandoverPackets.WalkSteps) break;
            }
        else
            await foreach (var step in Engine.WalkAsync(Query(words), HandoverPackets.Walk))
            {
                held = step.Items;
                if (step.Number == HandoverPackets.WalkSteps) break;
            }
        return await FoundAsync(held);
    }

    /// <summary>One step out from an entry: what was written around it and what it is linked to.</summary>
    internal async Task<HandoverSight> WanderAsync(MemoryItem from)
    {
        if (_dream is not { } dream) return new(Ran(await ((IExpandableMemory)Engine).ExpandAsync(Opening(from.Reference))).Items);
        var opened = await dream.Graph.ExpandAsync(Opening(Refined(from) ? from.Reference : _dreamt[Originals(from)[0]]));
        return new([.. opened.Items, .. opened.Additions]);
    }

    /// <summary>Back to what an entry belongs to. An original opens the record it was written in, oldest first; a refinement opens the
    /// originals it was condensed from. A dream keeps one node for one text, so in its reading two records that hold the same words are one
    /// path: a record is always reread where it was written.</summary>
    internal async Task<HandoverSight> RetraceAsync(MemoryItem from)
    {
        if (_dream is { } dream && Refined(from))
            return new((await dream.Graph.ExpandAsync(Opening(from.Reference) with { Lens = MemoryLenses.Lookup })).Items);
        var engine = (IExpandableMemory)Engine;
        var starts = Originals(from).Select(id => new MemoryRef(Engine.Name, _ids.First(p => p.Value == id).Key)).ToList();
        async Task<IReadOnlyList<MemoryItem>> Beside(MemoryRef entry) =>
            Ran(await engine.ExpandAsync(Opening(entry) with { IncludedKinds = AlongTheRecord })).Items;

        // outward from the entry a neighbour at a time, so a long record is cut at both ends and never in the middle
        var held = new Dictionary<MemoryRef, MemoryItem>();
        var next = new Queue<MemoryRef>(starts);
        var beyond = new List<MemoryItem>();
        while (next.TryDequeue(out var entry))
            foreach (var item in await Beside(entry))
            {
                if (held.ContainsKey(item.Reference)) continue;
                if (held.Count == RetraceItems) { beyond.Add(item); continue; }
                held.Add(item.Reference, item);
                if (!starts.Contains(item.Reference)) next.Enqueue(item.Reference);
            }
        // the engine numbers its entries as they are written
        static long Written(MemoryItem item) => long.Parse(item.Reference.Id, CultureInfo.InvariantCulture);
        var items = held.Values.OrderBy(Written).ToList();
        return new(items, beyond.Any(b => Written(b) < Written(items[0])), beyond.Any(b => Written(b) > Written(items[^1])));
    }

    private static MemoryRecall Ran(MemoryRecall recall) => recall.Ran == MemorySources.None ? throw new InvalidDataException("The memory did not answer.") : recall;

    public void Dispose()
    {
        if (_dream is { } dream)
        {
            dream.Host.Dispose();
            HandoverPackets.Remembered.Forget(dream.Path);
        }
        _host.Dispose();
        if (!_keep) HandoverPackets.Remembered.Forget(_path);
        else SqliteConnection.ClearPool(new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _path }.ToString()));
    }
}
