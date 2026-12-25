using System.Text.Json;
using Lyntai.Inference;
using Lyntai.Memory;
using Lyntai.Memory.Engines;
using Lyntai.Storage.InMemory;
using Lyntai.Tests.Fakes;

namespace Lyntai.Tests.Memory;

/// <summary>
/// <b>The same words can be more than one happening, and only when the caller says so</b> (<c>docs/DECISIONS.md</c> D417):
/// <see cref="MemoryWrite.Occurrence"/> is part of an entry's identity beside its content. What each store owes it is
/// <see cref="MemoryGraphStoreContract"/>'s; these hold the engine, the blend, the file and the engines that keep one entry per text.
/// </summary>
public class MemoryOccurrenceTests
{
    private const string Name = "occ";

    private static GraphMemoryEngine Engine(IMemoryGraphStore? store = null, GraphMemorySeams? seams = null) =>
        new(Name, store ?? new InMemoryMemoryGraphStore(), null, seams);

    private static MemoryWrite Night(string? occurrence = null, string? key = null) =>
        new("t", "s", "good night") { Occurrence = occurrence, OperationKey = key };

    [Fact]
    public async Task Words_with_no_occurrence_refresh_one_entry_and_each_stated_one_is_its_own()
    {
        var engine = Engine();
        var plain = (await engine.RememberAsync(Night())).Reference;
        var monday = (await engine.RememberAsync(Night("chat/1"))).Reference;

        Assert.Equal(plain, (await engine.RememberAsync(Night())).Reference);
        Assert.Equal(monday, (await engine.RememberAsync(Night("chat/1"))).Reference);
        Assert.NotEqual(plain, monday);
        var recalled = (await engine.RecallAsync(new MemoryQuery("t", "s", "night", Detail: MemoryDetail.Full))).Items;
        Assert.Equal([(plain, null), (monday, "chat/1")], recalled.Select(i => (i.Reference, i.Occurrence)).OrderBy(i => i.Reference.Id));
        Assert.All(recalled, i => Assert.Equal("good night", i.Content));

        Assert.Equal((monday, "chat/1"), await engine.FindAsync("t", "s", "good night", "chat/1") is { } found ? (found.Reference, found.Occurrence) : default);
        Assert.Null(await engine.FindAsync("t", "s", "good night", "chat/2"));
    }

    [Fact]
    public async Task One_occurrence_can_supersede_dispute_and_link_another_in_the_same_words()
    {
        var engine = Engine();
        var first = (await engine.RememberAsync(Night("1"))).Reference;
        var second = (await engine.RememberAsync(Night("2") with { Supersedes = [first] })).Reference;
        var third = (await engine.RememberAsync(Night("3") with { Disputes = [second], Links = [new(second, "echoes")] })).Reference;

        Assert.Equal([second, third], (await engine.RecallAsync(new MemoryQuery("t", "s", "night"))).Items.Select(i => i.Reference).OrderBy(r => r.Id));
        // the entry itself is still refused, by its whole identity
        await Assert.ThrowsAsync<ArgumentException>(() => engine.RememberAsync(Night("3") with { Links = [new(third, "echoes")] }));

        // an ended occurrence stays ended and says what can be done instead
        var live = (await engine.RememberAsync(new MemoryWrite("t", "s", "good evening"))).Reference;
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => engine.RememberAsync(Night("1") with { Supersedes = [live] }));
        Assert.Contains($"entry '{first.Id}', which has ended", refused.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(MemoryWrite.Occurrence), refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_keyed_write_that_names_another_occurrence_is_another_call()
    {
        var engine = Engine();
        await engine.RememberAsync(Night("1", key: "k"));

        Assert.True((await engine.RememberAsync(Night("1", key: "k"))).Receipt!.Replayed);
        await Assert.ThrowsAsync<MemoryKeyConflictException>(() => engine.RememberAsync(Night("2", key: "k")));
        await Assert.ThrowsAsync<MemoryKeyConflictException>(() => engine.RememberAsync(Night(key: "k")));
    }

    [Fact]
    public async Task Another_occurrence_is_a_neighbour_by_meaning_and_the_entry_itself_never_is()
    {
        var engine = Engine(seams: new GraphMemorySeams
        {
            Providers = [new FakeVectorProvider()], Vectors = new InMemoryVectorStore(), Linking = TestLinking.SimilarAbove(0.1),
        });
        async Task<int> Degree(MemoryRef entry) => (await engine.ExpandAsync(new MemoryExpansion(entry) { Chosen = false })).Items[0].Degree;

        var plain = (await engine.RememberAsync(Night())).Reference;
        await engine.RememberAsync(Night());
        Assert.Equal(0, await Degree(plain));

        var other = (await engine.RememberAsync(Night("chat/1"))).Reference;
        await engine.RememberAsync(Night("chat/1"));
        Assert.Equal((1, 1), (await Degree(plain), await Degree(other)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(null)]
    public async Task An_occurrence_that_is_not_one_is_refused_before_anything_is_written(string? occurrence)
    {
        var store = new InMemoryMemoryGraphStore();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            Engine(store).RememberAsync(Night(occurrence ?? new string('x', MemoryLimits.MaxOccurrenceChars + 1))));

        Assert.Equal(0, (await store.CountAsync(Name, "t", null)).Entries);
        await Engine(store).RememberAsync(Night(new string('x', MemoryLimits.MaxOccurrenceChars)));
    }

    [Fact]
    public async Task What_keeps_one_entry_per_text_refuses_an_occurrence_and_a_blend_sends_it_where_it_is_kept()
    {
        var words = new LexicalMemoryEngine("b/words", new InMemoryMemoryStore(new LyntaiOptions()));
        var graph = new GraphMemoryEngine("b/graph", new InMemoryMemoryGraphStore());
        var old = Engine(new DelegatingGraphStore());   // a store an application wrote before this existed
        Assert.False(old.HoldsOccurrences);
        await Assert.ThrowsAsync<NotSupportedException>(() => words.RememberAsync(Night("1")));
        await Assert.ThrowsAsync<NotSupportedException>(() => old.RememberAsync(Night("1")));
        await Assert.ThrowsAsync<NotSupportedException>(() => old.FindAsync("t", "s", "good night", null));
        await old.RememberAsync(Night());

        var blend = new CompositeMemoryEngine("b", [words, graph]);
        Assert.True(blend.HoldsOccurrences);
        Assert.Equal("b/words", (await blend.RememberAsync(Night())).Reference.Engine);
        var kept = (await blend.RememberAsync(Night("1"))).Reference;
        Assert.Equal("b/graph", kept.Engine);
        Assert.Equal(kept, (await blend.FindAsync("t", "s", "good night", "1"))?.Reference);

        await Assert.ThrowsAsync<NotSupportedException>(() =>
            new CompositeMemoryEngine("b", [words, graph]) { WriteRouting = MemoryWriteRouting.EveryCapable }.RememberAsync(Night("2")));
        await Assert.ThrowsAsync<NotSupportedException>(() => new CompositeMemoryEngine("b", [words]).RememberAsync(Night("2")));
        Assert.Null(await blend.FindAsync("t", "s", "good night", "2"));
    }

    [Fact]
    public async Task A_file_carries_each_occurrence_at_a_version_an_older_reader_refuses()
    {
        var home = Engine();
        await home.RememberAsync(Night());
        await home.RememberAsync(Night("chat/1") with { Recheck = "ask" });
        await home.RememberAsync(Night("chat/2"));
        var file = new StringWriter();
        await home.ExportAsync("t", "s", file);

        // the ordinary entry's line is the one it always was
        Assert.Equal([(1, null), (3, "chat/1"), (3, "chat/2")], file.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => JsonElement.Parse(l)).Where(l => l.GetProperty("record").GetString() == "graph")
            .Select(l => (l.GetProperty("v").GetInt32(), l.TryGetProperty("occurrence", out var o) ? o.GetString() : null)));

        var away = Engine();
        Assert.Equal(3, (await away.ImportAsync("t", "s", new StringReader(file.ToString()))).Imported);
        Assert.Equal(0, (await away.ImportAsync("t", "s", new StringReader(file.ToString()))).Imported);
        Assert.Equal("ask", (await away.FindAsync("t", "s", "good night", "chat/1"))!.Recheck);
    }
}
