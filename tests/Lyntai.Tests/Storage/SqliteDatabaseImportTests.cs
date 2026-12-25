using System.Security.Cryptography;
using System.Text;
using Dapper;
using Lyntai.Inference;
using Lyntai.Inference.Budgeting;
using Lyntai.Jobs;
using Lyntai.Memory;
using Lyntai.Storage;
using Lyntai.Storage.Sqlite;
using Lyntai.Storage.Sqlite.Migrations;
using Lyntai.Tests.Fakes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Lyntai.Tests.Storage;

/// <summary>A database the released 3.5.3 wrote (<c>OldDatabases/lyntai-3.5.3.db</c>, made by <c>devtools/old-database</c>), carried into a
/// new one: what an application then finds, what stays behind and says so, and that the old file is never touched.</summary>
public sealed class SqliteDatabaseImportTests : IDisposable
{
    private static readonly string Sample = Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "Storage", "OldDatabases", "lyntai-3.5.3.db"));

    private readonly string _dir = Directory.CreateDirectory(Path.Combine(TestPaths.TestDbsDir, $"import-{Guid.NewGuid():N}")).FullName;
    private string Old => Path.Combine(_dir, "old.db");
    private string New => Path.Combine(_dir, "new.db");

    public SqliteDatabaseImportTests() => File.Copy(Sample, Old);

    public void Dispose()
    {
        foreach (var file in Directory.GetFiles(_dir, "*.db"))
            using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file }.ToString())) SqliteConnection.ClearPool(c);
        foreach (var file in Directory.GetFiles(_dir)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_dir, recursive: true);
    }

    private ServiceProvider App(string? path = null)
    {
        var services = new ServiceCollection();
        services.AddLyntai(b => b.UseSqliteStorage(path ?? New).UseSqliteVectorStore().UseSqliteUsageTracking().AddUsageBudget()
            .AddProvider(_ => new Letters(), Letters.Declared).AddSemanticMemory().AddMemoryEngine("notes", e => e.UseGraph()));
        return services.BuildServiceProvider();
    }

    // folders too: an import works in one
    private static string[] Files(string dir) => [.. Directory.GetFileSystemEntries(dir).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal)];

    private static string Hash(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));

    // ── what the application finds ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task What_was_remembered_is_found_with_its_source_under_the_reference_it_always_had()
    {
        SqliteDatabaseImport.Run(Old, New);
        await using var app = App();
        var notes = app.GetRequiredService<IMemoryEngineFactory>().Get("notes");

        var keys = (await notes.RecallAsync(new MemoryQuery("hall", null, "spare key", Detail: MemoryDetail.Full) { Lens = MemoryLenses.Lookup })).Items;
        Assert.Equal(("The spare key of the hall is with Tom now, not with Mei.", "letter of 9 March"),
            keys.Where(i => i.Reference.Id == "2").Select(i => (i.Content, i.Metadata!["source"])).Single());
        Assert.Contains(keys, i => i.Reference.Id == "1");
        var chinese = Assert.Single((await notes.RecallAsync(new MemoryQuery("hall", "people", "备用钥匙", 1, Detail: MemoryDetail.Full))).Items);
        Assert.Equal("微信，3月6日", chinese.Metadata!["source"]);
        Assert.Equal(MemoryGrade.Authoritative, (await notes.RecallAsync(new MemoryQuery("hall", "rules", "80 a night"))).Items.Single(i => i.Reference.Id == "3").Grade);

        // the same words are the same entry, and a new one never takes a number an old reference could still name
        Assert.Equal("4", (await notes.RememberAsync(new MemoryWrite("hall", "people", "The choir rehearses in the hall on Sundays."))).Reference.Id);
        Assert.True(long.Parse((await notes.RememberAsync(new MemoryWrite("hall", "people", "The door sticks."))).Reference.Id) > 7);
    }

    [Fact]
    public async Task Links_come_under_todays_names_and_the_applications_own_as_it_named_them()
    {
        SqliteDatabaseImport.Run(Old, New);
        using (var conn = new SqliteConnectionFactory(New).Open())
            Assert.Equal([("", 12L), ("corrects", 1L), (MemoryEdgeKinds.Resembles, 6L), (MemoryEdgeKinds.SharesSubject, 6L)],
                conn.Query<(string, long)>("SELECT kind, COUNT(*) FROM lyntai_memory_edge GROUP BY kind ORDER BY kind"));

        await using var app = App();
        var notes = (IExpandableMemory)app.GetRequiredService<IMemoryEngineFactory>().Get("notes");
        var beside = await notes.ExpandAsync(new MemoryExpansion(new MemoryRef("notes/graph", "2")) { TaskKey = "hall", Hops = 1, IncludedKinds = ["corrects"] });
        Assert.Contains(beside.Items, i => i.Reference.Id == "1" && i.Reach?.Kind == "corrects");
    }

    [Fact]
    public async Task An_old_fact_can_be_corrected_the_way_a_new_one_is()
    {
        SqliteDatabaseImport.Run(Old, New);
        await using var app = App();
        var notes = app.GetRequiredService<IMemoryEngineFactory>().Get("notes");
        var next = await notes.RememberAsync(new MemoryWrite("hall", "people", "The spare key of the hall is with Lin.") { Supersedes = [new MemoryRef("notes/graph", "2")] });

        async Task<string[]> Keys(MemoryValidityReading reading) => [.. (await notes.RecallAsync(
            new MemoryQuery("hall", "people", "spare key hall") { Validity = reading, Lens = MemoryLenses.Lookup })).Items.Select(i => i.Reference.Id)];
        Assert.DoesNotContain("2", await Keys(MemoryValidityReading.Current));
        Assert.Contains(next.Reference.Id, await Keys(MemoryValidityReading.Current));
        Assert.Contains("2", await Keys(MemoryValidityReading.History));
    }

    [Fact]
    public async Task How_well_an_entry_was_remembered_comes_with_it()
    {
        SqliteDatabaseImport.Run(Old, New);
        const string state = "SELECT id, recall_count, CAST(stability AS REAL), CAST(difficulty AS REAL), encoding_ordinal, encoding_at, created_at FROM lyntai_memory_node ORDER BY id";
        using var was = new SqliteConnection($"Data Source={Old};Mode=ReadOnly;Pooling=False");
        using var now = new SqliteConnectionFactory(New).Open();
        Assert.Equal(was.Query<(long, long, double, double, long, string, string)>(state), now.Query<(long, long, double, double, long, string, string)>(state));
        Assert.Equal(9, await now.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM lyntai_memory_review"));
        Assert.Equal(1, await now.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM lyntai_memory_position WHERE engine = 'notes/graph'"));
    }

    [Fact]
    public async Task Everything_else_the_application_kept_is_there()
    {
        SqliteDatabaseImport.Run(Old, New);
        await using var app = App();
        T Get<T>() where T : notnull => app.GetRequiredService<T>();

        var curated = await Get<ICuratedMemoryStore>().ListAsync(taskKey: "hall");
        Assert.Equal([("Mei drinks tea.", true), ("No shoes on the stage.", false)], curated.Select(c => (c.Content, c.Enabled)).OrderBy(c => c.Content));
        Assert.Equal("chat, 3 March", curated.Single(c => c.Enabled).Metadata!["source"]);
        Assert.Equal(4, await Get<ICuratedMemoryStore>().AddAsync("rule", "New."));       // 3 was removed, and is not handed out again
        Assert.Equal("The piano was tuned in February.", Assert.Single(await Get<IMemoryStore>().RecallAsync("hall", "facts", "piano")).Content);
        Assert.Equal("The stage lights are on the left wall.", Assert.Single(await Get<ISemanticMemory>().RecallAsync("hall", "facts", "stage lights left wall", 1)).Content);
        Assert.Equal("你好，礼堂", await Get<IKeyValueStore>().GetAsync("app.greeting"));
        var said = await Get<IConversationStore>().GetMessagesAsync("talk-1");
        Assert.Equal(["Who has the key?", "Tom has it."], said.Select(m => m.Payload));
        Assert.Contains("notes/memory#2", said[1].Metadata);
        Assert.Equal([("Good day {name}", true), ("Hello {name}", false)],
            (await Get<IPromptVersionStore>().HistoryAsync("greet")).Select(p => (p.Template, p.IsActive)).OrderBy(p => p.Template));
        Assert.Equal(0.5, Assert.Single(await Get<IScoreStore>().GetAsync("run-1")).Score);
        Assert.Equal("answer", Assert.Single((await Get<ITraceStore>().GetAsync("run-1"))!.Steps).Label);
        Assert.Equal(new UsageTotals(100, 20, 0.25, 1), await Get<IUsageTracker>().TotalAsync("chat"));
        Assert.Equal([("first", JobStatus.Succeeded), ("second", JobStatus.Dead)],
            (await Get<IJobQueue>().ListAsync()).Select(j => (j.Payload, j.Status)).OrderBy(j => j.Payload));
    }

    // ── what does not come, and the old file ─────────────────────────────────────────────────────

    [Fact]
    public void What_stays_behind_is_named_with_the_reason()
    {
        var result = SqliteDatabaseImport.Run(Old, New);

        Assert.Equal([("bookings", 1L), ("lyntai_job", 2L), ("lyntai_response_cache", 1L)], result.Left.Select(l => (l.Name, l.Rows)));
        Assert.Contains("not Lyntai's", result.Left[0].Why);
        Assert.Contains("not finished", result.Left[1].Why);
        Assert.Equal((5L, 25L, 2L), (result.Imported["lyntai_memory_node"], result.Imported["lyntai_memory_edge"], result.Imported["lyntai_job"]));
        Assert.DoesNotContain("lyntai_response_cache", result.Imported.Keys);
    }

    [Fact]
    public void The_old_file_is_not_changed_nor_joined_by_another_even_when_it_is_read_only()
    {
        File.SetAttributes(Old, FileAttributes.ReadOnly);
        var (hash, at) = (Hash(Old), File.GetLastWriteTimeUtc(Old));

        Assert.Null(SqliteDatabaseImport.Run(Old, New).NotDeleted);

        Assert.Equal((hash, at), (Hash(Old), File.GetLastWriteTimeUtc(Old)));
        Assert.Equal(["new.db", "old.db"], Files(_dir));          // no copy, journal or half-made database is left either
    }

    [Fact]
    public void Text_withdrawn_from_the_old_database_does_not_come_in_its_empty_pages()
    {
        static bool Holds(string file, string words) => File.ReadAllBytes(file).AsSpan().IndexOf(Encoding.UTF8.GetBytes(words)) >= 0;
        Assert.True(Holds(Old, "zebra-quartz-7719"));             // 3.5.3 left it there after the forget

        SqliteDatabaseImport.Run(Old, New);

        Assert.False(Holds(New, "zebra-quartz-7719"));
        Assert.True(Holds(New, "The hall costs 80 a night."));
    }

    [Fact]
    public async Task What_a_crash_left_in_the_journal_beside_the_file_comes_too()
    {
        var crashed = Path.Combine(_dir, "crashed.db");
        using (var conn = new SqliteConnection($"Data Source={Old};Pooling=False"))
        {
            conn.Open();
            conn.Execute("PRAGMA wal_autocheckpoint=0; INSERT INTO lyntai_kv (key, value, updated_at) VALUES ('late', 'kept', '2026-01-01T00:00:00Z')");
            foreach (var suffix in new[] { "", "-wal" })
                using (var from = new FileStream(Old + suffix, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var to = File.Create(crashed + suffix)) from.CopyTo(to);
        }
        var before = (Hash(crashed), Hash(crashed + "-wal"));

        SqliteDatabaseImport.Run(crashed, New);

        Assert.Equal(before, (Hash(crashed), Hash(crashed + "-wal")));
        await using var app = App();
        Assert.Equal("kept", await app.GetRequiredService<IKeyValueStore>().GetAsync("late"));
    }

    [SkippableFact]
    public void A_database_somebody_still_writes_to_is_refused()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "only Windows says that another process has a file open");
        using var writer = new SqliteConnectionFactory(Old).Open();

        Assert.Contains("in use", Assert.Throws<IOException>(() => SqliteDatabaseImport.Run(Old, New)).Message);

        Assert.False(File.Exists(New));
    }

    // ── what is refused, and what a stop leaves ──────────────────────────────────────────────────

    [Fact]
    public void An_import_never_writes_into_a_database_that_is_there()
    {
        File.WriteAllText(New, "somebody's");
        Assert.Throws<IOException>(() => SqliteDatabaseImport.Run(Old, New));
        Assert.Equal("somebody's", File.ReadAllText(New));

        Assert.Throws<ArgumentException>(() => SqliteDatabaseImport.Run(Old, Path.Combine(_dir, ".", "old.db")));
        Assert.Throws<ArgumentException>(() => SqliteDatabaseImport.Run(Old, Path.Combine(_dir, "none.db"), StorageFeature.None));
        Assert.Throws<FileNotFoundException>(() => SqliteDatabaseImport.Run(Path.Combine(_dir, "gone.db"), Path.Combine(_dir, "x.db")));
        Assert.Equal(["new.db", "old.db"], Files(_dir));
    }

    [Fact]
    public void An_import_that_stops_leaves_no_database_an_application_could_take_for_a_whole_one()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Throws<OperationCanceledException>(() => SqliteDatabaseImport.Run(Old, New, ct: stop.Token));
        Assert.Equal(["old.db"], Files(_dir));

        File.WriteAllText(Path.Combine(_dir, "broken.db"), "no database at all");
        Assert.Throws<InvalidDataException>(() => SqliteDatabaseImport.Run(Path.Combine(_dir, "broken.db"), New));
        File.Delete(Path.Combine(_dir, "broken.db"));
        Assert.Equal(["old.db"], Files(_dir));

        SqliteDatabaseImport.Run(Old, New);                       // and neither is in the way of the next one
        Assert.Equal(["new.db", "old.db"], Files(_dir));
    }

    // ── the files beside it, and imports beside each other ───────────────────────────────────────

    [Theory]
    [InlineData(".old-copy")]
    [InlineData(".importing")]
    public void An_old_database_is_only_read_whatever_it_is_called(string ending)
    {
        File.Move(Old, New + ending);
        var hash = Hash(New + ending);

        var result = SqliteDatabaseImport.Run(New + ending, New);

        Assert.Equal(5, result.Imported["lyntai_memory_node"]);
        Assert.Equal(["new.db", "new.db" + ending], Files(_dir));
        Assert.Equal(hash, Hash(New + ending));
    }

    [Fact]
    public void Whatever_else_is_beside_the_new_database_stays_whether_the_import_succeeds_or_not()
    {
        var theirs = new[] { "", "-wal", "-shm", "-journal" }.SelectMany(s => new[] { $"{New}.old-copy{s}", $"{New}.importing{s}" }).ToList();
        theirs.Add(Path.Combine(Directory.CreateDirectory(New + ".importing-0a1b2c3d.4e5").FullName, "old.db"));   // of an import that runs, or was killed
        foreach (var file in theirs) File.WriteAllText(file, "somebody's " + file);
        var before = Files(_dir);

        Assert.Throws<InvalidDataException>(() => SqliteDatabaseImport.Run(theirs[0], New));
        Assert.Equal(before, Files(_dir));
        SqliteDatabaseImport.Run(Old, New);

        Assert.Equal([.. before.Append("new.db").Order(StringComparer.Ordinal)], Files(_dir));
        Assert.All(theirs, file => Assert.Equal("somebody's " + file, File.ReadAllText(file)));
    }

    [Fact]
    public async Task Of_imports_into_one_place_at_once_one_is_whole_and_the_others_are_told()
    {
        using var together = new Barrier(4);
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Factory.StartNew(() =>
        {
            together.SignalAndWait();
            return Record.Exception(() => SqliteDatabaseImport.Run(Old, New));
        }, TaskCreationOptions.LongRunning)));

        Assert.Single(outcomes, e => e is null);
        Assert.All(outcomes.Where(e => e is not null), e => Assert.Contains("there already", Assert.IsType<IOException>(e).Message));
        Assert.Equal(["new.db", "old.db"], Files(_dir));
        using var conn = new SqliteConnectionFactory(New).Open();
        Assert.Equal(("ok", 5L), (conn.ExecuteScalar<string>("PRAGMA integrity_check"), conn.ExecuteScalar<long>("SELECT COUNT(*) FROM lyntai_memory_node")));
    }

    [SkippableFact]
    public async Task A_folder_that_cannot_be_deleted_is_named_and_the_import_counts_all_the_same()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "only Windows keeps a file that is open from being deleted");
        using var done = new CancellationTokenSource();
        var holding = Task.Factory.StartNew(() =>       // as a virus scanner does with a new file
        {
            while (!done.IsCancellationRequested)
                try
                {
                    foreach (var folder in Directory.GetDirectories(_dir))
                        return File.Open(Path.Combine(folder, "old.db"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                }
                catch (IOException) { /* not there yet, or still being written */ }
            return null;
        }, TaskCreationOptions.LongRunning);

        var result = SqliteDatabaseImport.Run(Old, New);
        done.Cancel();

        using (var held = await holding) Assert.NotNull(held);
        Assert.Equal(5, result.Imported["lyntai_memory_node"]);
        Assert.Equal(_dir, Path.GetDirectoryName(result.NotDeleted));
        Assert.Equal(["new.db", Path.GetFileName(result.NotDeleted)!, "old.db"], Files(_dir));
    }

    [Theory]
    [InlineData("-wal")]
    [InlineData("-journal")]
    public void A_journal_left_by_a_database_that_is_gone_is_refused_and_kept_since_it_would_be_read_into_the_new_one(string journal)
    {
        File.WriteAllText(New + journal, "of another database");

        Assert.Contains("new.db" + journal, Assert.Throws<IOException>(() => SqliteDatabaseImport.Run(Old, New)).Message);

        Assert.Equal(["new.db" + journal, "old.db"], Files(_dir));
        Assert.Equal("of another database", File.ReadAllText(New + journal));
    }

    [Fact]
    public void What_a_reader_of_a_database_that_is_gone_left_there_is_in_nobodys_way()
    {
        File.WriteAllBytes(New + "-wal", []);
        File.WriteAllBytes(New + "-shm", new byte[32768]);

        SqliteDatabaseImport.Run(Old, New);

        using var conn = new SqliteConnectionFactory(New).Open();
        Assert.Equal(("ok", 5L), (conn.ExecuteScalar<string>("PRAGMA integrity_check"), conn.ExecuteScalar<long>("SELECT COUNT(*) FROM lyntai_memory_node")));
    }

    [Theory]
    [InlineData("-wal")]
    [InlineData("-shm")]
    [InlineData("-journal")]
    public void Neither_database_may_take_the_name_of_a_file_sqlite_keeps_beside_the_other(string ending)
    {
        var hash = Hash(Old);
        Assert.Throws<ArgumentException>(() => SqliteDatabaseImport.Run(Old, Old + ending));
        Assert.Equal(["old.db"], Files(_dir));

        File.Move(Old, New + ending);
        Assert.Throws<ArgumentException>(() => SqliteDatabaseImport.Run(New + ending, New));
        Assert.Equal(["new.db" + ending], Files(_dir));
        Assert.Equal(hash, Hash(New + ending));
    }

    [Fact]
    public void A_file_that_is_no_lyntai_database_or_a_newer_versions_is_refused_by_name()
    {
        var other = Path.Combine(_dir, "other.db");
        using (var conn = new SqliteConnection($"Data Source={other};Pooling=False")) conn.Execute("CREATE TABLE t (x)");
        Assert.Contains("no Lyntai", Assert.Throws<InvalidDataException>(() => SqliteDatabaseImport.Run(other, New)).Message);

        using (var conn = new SqliteConnection($"Data Source={Old};Pooling=False"))
            conn.Execute("INSERT INTO lyntai_version_info (Version) VALUES (299901010000)");
        Assert.Contains("newer", Assert.Throws<InvalidDataException>(() => SqliteDatabaseImport.Run(Old, New)).Message);
        Assert.False(File.Exists(New));
    }

    [Fact]
    public void Rows_that_point_at_an_entry_already_gone_stay_behind_and_are_counted()
    {
        using (var conn = new SqliteConnection($"Data Source={Old};Pooling=False;Foreign Keys=False"))
            conn.Execute("DELETE FROM lyntai_memory_node WHERE id = 1");   // as a host's own connections without foreign keys did

        var result = SqliteDatabaseImport.Run(Old, New);

        Assert.Equal(4, result.Imported["lyntai_memory_node"]);
        var left = result.Left.Where(l => l.Why.Contains("gone")).ToDictionary(l => l.Name, l => l.Rows);
        Assert.Equal(2, left["lyntai_memory_subject"]);
        Assert.Equal(25, left["lyntai_memory_edge"] + result.Imported["lyntai_memory_edge"]);
    }

    [Fact]
    public void Only_the_domains_asked_for_get_a_table_and_the_rest_are_named()
    {
        var result = SqliteDatabaseImport.Run(Old, New, StorageFeature.KeyValue | StorageFeature.Conversation);

        Assert.Equal(["lyntai_kv", "lyntai_message", "lyntai_thread"], result.Imported.Keys.Order(StringComparer.Ordinal));
        Assert.Contains(result.Left, l => l.Name == "lyntai_memory_node" && l.Rows == 5 && l.Why.Contains("not asked for"));
        using var conn = new SqliteConnectionFactory(New).Open();
        Assert.Equal(0, conn.ExecuteScalar<long>("SELECT COUNT(*) FROM sqlite_master WHERE name = 'lyntai_memory_node'"));
    }

    // ── the old file where a new one is expected ─────────────────────────────────────────────────

    [Fact]
    public async Task An_application_given_an_old_database_is_told_to_import_it_and_the_file_stays_as_it_was()
    {
        var hash = Hash(Old);
        var told = Assert.Throws<InvalidOperationException>(() => App(Old)).Message;
        Assert.Contains(nameof(SqliteDatabaseImport), told);
        Assert.Contains(Old, told);
        await Assert.ThrowsAsync<InvalidOperationException>(() => MigrationRunnerService.MigrateUpAsync(Old));

        Assert.Equal(hash, Hash(Old));
        Assert.Equal(["old.db"], Files(_dir));
    }

    [Fact]
    public async Task An_old_database_that_holds_nothing_or_nothing_that_changed_shape_is_opened()
    {
        using (var conn = new SqliteConnection($"Data Source={Old};Pooling=False"))
        {
            conn.Execute("PRAGMA foreign_keys=ON");
            foreach (var table in conn.Query<string>("SELECT name FROM pragma_table_list WHERE schema = 'main' AND type = 'table' AND name LIKE 'lyntai%' AND name <> 'lyntai_version_info'").ToList())
                conn.Execute($"DELETE FROM {table}");
        }
        await using (var app = App(Old)) await app.GetRequiredService<IKeyValueStore>().SetAsync("a", "b");
        await using (var app = App(Old)) Assert.Equal("b", await app.GetRequiredService<IKeyValueStore>().GetAsync("a"));

        // a database of this version with a few domains takes another one later, whatever it holds
        MigrationRunnerService.MigrateUp(New, StorageFeature.KeyValue);
        using (var conn = new SqliteConnectionFactory(New).Open()) conn.Execute("INSERT INTO lyntai_kv (key, value, updated_at) VALUES ('a', 'b', '')");
        MigrationRunnerService.MigrateUp(New, StorageFeature.KeyValue | StorageFeature.Memory);
        MigrationRunnerService.MigrateUp(New);
    }

    [Fact]
    public async Task A_database_this_version_made_can_be_imported_as_well_with_its_corrections()
    {
        SqliteDatabaseImport.Run(Old, New);
        await using (var app = App())
            await app.GetRequiredService<IMemoryEngineFactory>().Get("notes").RememberAsync(
                new MemoryWrite("hall", "people", "The spare key of the hall is with Lin.") { Supersedes = [new MemoryRef("notes/graph", "2")], Occurrence = "10 March" });
        var again = Path.Combine(_dir, "again.db");

        SqliteDatabaseImport.Run(New, again);

        await using var next = App(again);
        var held = (await next.GetRequiredService<IMemoryEngineFactory>().Get("notes").RecallAsync(
            new MemoryQuery("hall", "people", "spare key hall") { Validity = MemoryValidityReading.History, Lens = MemoryLenses.Lookup })).Items;
        Assert.Equal("8", held.Single(i => i.Reference.Id == "2").Validity!.SupersededBy!.Value.Id);
    }

    /// <summary>The vector backend the sample was written with (<c>devtools/old-database</c>).</summary>
    private sealed class Letters : IVectorProvider
    {
        public static readonly ProviderCapabilities Declared = new()
        {
            Accepts = [ProviderKinds.Text], Produces = [ProviderKinds.Vector], Operations = [ProviderOperation.Complete],
        };

        public string Id => "letters";
        public ProviderCapabilities Capabilities => Declared;

        public Task<VectorResponse> CallAsync(VectorRequest request, CancellationToken ct = default) =>
            Task.FromResult(VectorResponse.Success([.. request.Texts.Select(Of)]));

        private static float[] Of(string text)
        {
            var vector = new float[64];
            var t = text.ToLowerInvariant();
            for (var i = 0; i + 1 < t.Length; i++) vector[(t[i] * 31 + t[i + 1]) % 64]++;
            var length = MathF.Sqrt(vector.Sum(v => v * v));
            return length == 0 ? vector : [.. vector.Select(v => v / length)];
        }
    }
}
