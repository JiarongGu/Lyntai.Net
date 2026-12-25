// Fills a store the way an application on an old release would, everything invented: a village hall and its choir.
// dotnet run --project devtools/old-database [-p:LyntaiVersion=3.4.0] -- <folder> [backend]
// 3.4.0 and later compile as they are; an older release named its types otherwise. The backend:
//   none             old.db, a SQLite file
//   a connection     the same in a PostgreSQL database
//   files            the same in a folder of files (the domains that backend has)
using Lyntai;
using Lyntai.Inference;
using Lyntai.Inference.Budgeting;
using Lyntai.Inference.Caching;
using Lyntai.Jobs;
using Lyntai.Cortex;
using Lyntai.Memory;
using Lyntai.Memory.Annotation;
using Lyntai.Storage;
using Lyntai.Storage.Sqlite;
using Microsoft.Extensions.DependencyInjection;

var folder = Path.GetFullPath(args[0]);
var backend = args.ElementAtOrDefault(1) ?? "sqlite";
Directory.CreateDirectory(folder);
var file = Path.Combine(folder, "old.db");
if (backend == "sqlite" && File.Exists(file)) throw new IOException($"{file} is there already.");

var services = new ServiceCollection();
services.AddSingleton<IMemoryAnnotationPolicy>(new Words());
services.AddLyntai(cfg =>
{
    if (backend == "sqlite") cfg.UseSqliteStorage(file).UseSqliteVectorStore().UseSqliteUsageTracking().UseSqliteResponseCache();
    else if (backend == "files") cfg.UseFileSystemStorage(o => o.Root = Path.Combine(folder, "files"));
    else cfg.UsePostgresStorage(backend).UsePostgresVectorStore().UsePostgresUsageTracking().UsePostgresResponseCache();
    cfg.AddProvider(_ => new Letters(), Letters.Declared).AddSemanticMemory().AddUsageBudget().AddResponseCache()
        .AddMemoryEngine("notes", e => e.UseGraph());
});

await using (var sp = services.BuildServiceProvider())
{
    var notes = sp.GetRequiredService<IMemoryEngineFactory>().Get("notes");
    async Task<MemoryRef> Note(string scope, string words, string source, MemoryGrade grade = MemoryGrade.Inherit) =>
        (await notes.RememberAsync(new MemoryWrite("hall", scope, words, Grade: grade,
            Metadata: new Dictionary<string, string> { ["source"] = source }))).Reference;

    var mei = await Note("people", "The spare key of the hall is with Mei.", "chat, 3 March");
    var tom = await Note("people", "The spare key of the hall is with Tom now, not with Mei.", "letter of 9 March");
    var rent = await Note("rules", "The hall costs 80 a night.", "contract, page 2", MemoryGrade.Authoritative);
    var choir = await Note("people", "The choir rehearses in the hall on Sundays.", "chat, 5 March");
    await Note("people", "老李说礼堂的备用钥匙周三可以去拿。", "微信，3月6日");
    await Note("scratch", "A withdrawn sentence nobody should read again: zebra-quartz-7719.", "nobody");
    var links = (ILinkableMemory)notes;
    await links.LinkAsync(tom, mei, "corrects");          // the application's own word for it: 3.5.3 had none
    await links.LinkAsync(choir, rent);                   // and a link with no kind at all
    await notes.RememberAsync(new MemoryWrite("hall", "people", "The choir rehearses in the hall on Sundays.",
        Metadata: new Dictionary<string, string> { ["source"] = "chat, 5 March" }));
    foreach (var question in new[] { "spare key hall", "who has the spare key", "choir hall Sundays" })
        await notes.RecallAsync(new MemoryQuery("hall", null, question));
    await ((IForgettableMemory)notes).ForgetAsync("hall", "scratch");

    var curated = sp.GetRequiredService<ICuratedMemoryStore>();
    var tea = await curated.AddAsync("preference", "Mei drinks coffee.", taskKey: "hall", scope: "people",
        metadata: new Dictionary<string, string> { ["source"] = "chat, 3 March" });
    await curated.UpdateAsync(tea, content: "Mei drinks tea.");
    await curated.AddAsync("rule", "No shoes on the stage.", enabled: false, taskKey: "hall");
    await curated.RemoveAsync(await curated.AddAsync("rule", "Removed again."));

    var keywords = sp.GetRequiredService<IMemoryStore>();
    await keywords.RememberAsync("hall", "facts", "The piano was tuned in February.");
    await sp.GetRequiredService<ISemanticMemory>().RememberAsync("hall", "facts", "The stage lights are on the left wall.");

    await sp.GetRequiredService<IKeyValueStore>().SetAsync("app.greeting", "你好，礼堂");
    var talk = sp.GetRequiredService<IConversationStore>();
    await talk.CreateThreadAsync("talk-1", "The key", """{"place":"hall"}""");
    await talk.AppendMessageAsync("talk-1", "user", "Who has the key?");
    await talk.AppendMessageAsync("talk-1", "assistant", "Tom has it.", $$"""{"from":"notes/memory#{{tom.Id}}"}""");
    var prompts = sp.GetRequiredService<IPromptVersionStore>();
    await prompts.SaveAsync("greet", "Hello {name}", "Mei");
    await prompts.SaveAsync("greet", "Good day {name}", "Tom");

    if (backend != "files")
    {
        await sp.GetRequiredService<IScoreStore>().SaveAsync("run-1", [new ScoredResult("exact", "Exact", "quality", false, 0.5, "half")]);
        await sp.GetRequiredService<ITraceStore>().SaveAsync(new RunTrace
        {
            SessionId = "run-1", Mode = "chat", StartedAt = DateTimeOffset.UnixEpoch, Steps = [new TraceStep { Kind = "llm", Label = "answer" }],
        });
        await sp.GetRequiredService<IUsageTracker>().RecordAsync("chat", new ProviderUsage(100, 20, 0.25));
        await sp.GetRequiredService<IResponseCache>().SetAsync("a-key", new TextResponse("cached", ProviderVerdict.Ok));
        var jobs = sp.GetRequiredService<IJobStore>();
        await jobs.EnqueueAsync(new JobSpec("mail", "send", "first"));
        await jobs.CompleteAsync((await jobs.ClaimNextAsync("mail", "w", TimeSpan.FromMinutes(5)))!.Id, "w");
        await jobs.EnqueueAsync(new JobSpec("mail", "send", "second"));
        await jobs.DeadLetterAsync((await jobs.ClaimNextAsync("mail", "w", TimeSpan.FromMinutes(5)))!.Id, "w", "no such address");
        await jobs.EnqueueAsync(new JobSpec("mail", "send", "third"));
        await jobs.ClaimNextAsync("mail", "w", TimeSpan.FromMinutes(5));       // running when the application stopped
        await jobs.EnqueueAsync(new JobSpec("mail", "send", "fourth"));        // and one that never began
    }
}

if (backend == "sqlite")
{
    using (var connection = new SqliteConnectionFactory(file).Open())         // the application's own table beside Lyntai's
    using (var command = connection.CreateCommand())
    {
        command.CommandText = "CREATE TABLE bookings (id INTEGER PRIMARY KEY, who TEXT); INSERT INTO bookings (who) VALUES ('choir')";
        command.ExecuteNonQuery();
    }
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
}
Console.WriteLine($"{typeof(LyntaiOptions).Assembly.GetName().Version} wrote {(backend == "sqlite" ? file : backend)}");

/// <summary>A vector per text with no model: which pairs of letters it holds. The tests carry the same few lines.</summary>
internal sealed class Letters : IVectorProvider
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

/// <summary>What an entry is about: the words it names.</summary>
internal sealed class Words : IMemoryAnnotationPolicy
{
    public Task<MemoryAnnotation> AnnotateAsync(MemoryAnnotationRequest request, CancellationToken ct = default) =>
        Task.FromResult(new MemoryAnnotation([.. new[] { "hall", "spare key", "choir" }
            .Where(s => request.Write.Content.Contains(s, StringComparison.OrdinalIgnoreCase))]));
}
