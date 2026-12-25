using System.Text;
using Dapper;
using Lyntai.Memory;
using Lyntai.Memory.Engines;
using Lyntai.Storage.Sqlite;

namespace Lyntai.Tests.Storage;

/// <summary>A withdrawal leaves nothing in the database FILE (<c>docs/DECISIONS.md</c> D428): SQLite keeps a deleted row's bytes in its
/// page and FTS5 a deleted entry's words in its segments, where no recall finds them and any reader of the file does. The rows hold
/// the words in capitals and the trigram index in lower case, which is how the two are told apart here.</summary>
public sealed class SqliteForgetResidueTests : IDisposable
{
    private const string InARow = "ZQXJKV";
    private const string InTheIndex = "zqx";
    private readonly TempDb _db = new();

    public void Dispose() => _db.Dispose();

    private async Task<string> FileAsync()
    {
        await using (var conn = await _db.Factory.OpenAsync())
            await conn.ExecuteAsync("PRAGMA wal_checkpoint(TRUNCATE)");
        await using var file = new FileStream(_db.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var bytes = new MemoryStream();
        await file.CopyToAsync(bytes);
        return Encoding.Latin1.GetString(bytes.ToArray());
    }

    private async Task AssertHeldThenGoneAsync(Func<Task> forget)
    {
        var held = await FileAsync();
        Assert.Contains(InARow, held);
        Assert.Contains(InTheIndex, held);

        await forget();

        var left = await FileAsync();
        Assert.DoesNotContain(InARow, left);
        Assert.DoesNotContain(InTheIndex, left);
        await using var conn = await _db.Factory.OpenAsync();
        Assert.Equal("ok", await conn.ExecuteScalarAsync<string>("PRAGMA integrity_check"));
    }

    [Fact]
    public async Task A_forgotten_graph_entry_leaves_no_words_in_the_file_and_the_rest_is_still_found()
    {
        var engine = new GraphMemoryEngine("notes", new SqliteMemoryGraphStore(_db.Factory));
        for (var i = 0; i < 20; i++) await engine.RememberAsync(new MemoryWrite("me", "garden", $"The garden has {i} old roses"));
        var said = new MemoryWrite("me", "private", $"{InARow} is what was said", Metadata: new Dictionary<string, string> { ["source"] = InARow });
        await engine.RememberAsync(said);
        await engine.RememberAsync(said with { Headline = $"{InARow}, told again at greater length than the first time" });   // moves the row
        await engine.RecallAsync(new MemoryQuery("me", Query: "what was said"));

        await AssertHeldThenGoneAsync(() => engine.ForgetAsync("me", "private"));

        Assert.NotEmpty((await engine.RecallAsync(new MemoryQuery("me", Query: "old roses"))).Items);
    }

    [Fact]
    public async Task A_forgotten_keyword_entry_leaves_no_words_in_the_file()
    {
        var store = new SqliteMemoryStore(_db.Factory, new LyntaiOptions());
        for (var i = 0; i < 20; i++) await store.RememberAsync("me", "garden", $"The garden has {i} old roses");
        await store.RememberAsync("me", "private", $"{InARow} is what was said");

        await AssertHeldThenGoneAsync(() => store.ForgetAsync("me", "private"));

        Assert.NotEmpty(await store.RecallAsync("me", "garden", "old roses"));
    }
}
