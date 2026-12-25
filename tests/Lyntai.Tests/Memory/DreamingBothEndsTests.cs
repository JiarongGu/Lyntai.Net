using System.Globalization;
using System.Text.Json;
using Lyntai.Dreaming;
using Lyntai.Inference;
using Lyntai.Memory;
using Lyntai.Storage;
using Lyntai.Storage.Sqlite;
using Lyntai.Tests.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Lyntai.Tests.Memory;

// One entry a day, small budgets: what a dream reads when a backlog is larger than it can hold.
public sealed class DreamingBothEndsTests : IDisposable
{
    private readonly TempDb _db = new();
    private readonly DreamProvider _provider = new("reader");
    private ServiceProvider _host;
    private DateTimeOffset _now = new(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
    private int _days;
    private int _dreams;

    // Four rows a window. Two calls are one window and its check, four are two windows.
    private static readonly DreamOptions Both = new("dream", WindowSize: 4, MaxCalls: 4)
        { Recipe = DreamRecipe.Incremental | DreamRecipe.BothEnds };

    public DreamingBothEndsTests() => _host = Open();
    public void Dispose() { _host.Dispose(); _db.Dispose(); }

    private DreamJournal Journal => _host.GetRequiredService<DreamJournal>();
    private ICuratedMemoryStore Notes => _host.GetRequiredService<ICuratedMemoryStore>();

    private ServiceProvider Open()
    {
        var services = new ServiceCollection();
        services.AddLyntai(b =>
        {
            b.Services.AddSingleton<IModelProvider>(_provider);
            b.UseSqliteStorage(_db.Factory).AddDreaming(new(Grade: _ => MemoryGrade.Associative))
                .AddTextClient("dream", c => c.UseCandidates(new ProviderCandidate("reader", "large")));
            b.Services.AddSingleton<ICuratedMemoryStore>(new SqliteCuratedMemoryStore(_db.Factory, clock: () => _now));
        });
        return services.BuildServiceProvider();
    }

    private void Restart() { _host.Dispose(); _host = Open(); }

    private async Task Live(int days)
    {
        for (var i = 0; i < days; i++)
        {
            _days++;
            await Notes.AddAsync("note", $"day {_days} walked", taskKey: "t", scope: "s");
            _now = _now.AddDays(1);
        }
    }

    private async Task<long> Book(int days)
    {
        await Live(days);
        return await Journal.CreateAsync(new("t", "s"));
    }

    private void Propose(int windows = 1)
    {
        for (; windows > 0; windows--)
            _provider.Replies.Enqueue(new($$"""
                {"changes":[{"kind":"topic","text":"Walks {{++_dreams}}","evidence":[{"source":1},{"source":2}]}]}
                """, ProviderVerdict.Ok));
    }

    private void Decline() => _provider.Replies.Enqueue(new("""{"changes":[]}""", ProviderVerdict.Ok));

    private static int Day(string text) => int.Parse(text.Split(' ')[1], CultureInfo.InvariantCulture);

    /// <summary>The days in each prompt sent since the given call, in row order. A reopened dream counts as none.</summary>
    private int[][] Windows(int since) => [.. _provider.Calls.Skip(since).Select(call =>
    {
        using var doc = JsonDocument.Parse(call.Messages.Last().Content!);
        return doc.RootElement.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("text").GetString()!)
            .Where(t => t.StartsWith("day ", StringComparison.Ordinal)).Select(Day).ToArray();
    })];

    private async Task<(DreamPlan Plan, int[][] Windows)> Dream(long book, DreamOptions options)
    {
        var since = _provider.Calls.Count;
        var plan = await Journal.DreamAsync(book, options);
        return (plan, Windows(since));
    }

    private static HashSet<int> Unread(DreamPlan plan) =>
        [.. plan.Before.Sources.Where(s => plan.After.Deferred.Contains(s.Key)).Select(s => Day(s.Text))];

    [Fact]
    public async Task One_dream_reads_what_just_happened_and_the_oldest_backlog()
    {
        var book = await Book(40);
        Propose(2);
        var (oldest, _) = await Dream(book, Both with { Recipe = DreamRecipe.Incremental });
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8], Enumerable.Range(1, 40).Except(Unread(oldest)));
        Propose(2);
        var (plan, windows) = await Dream(book, Both);
        Assert.Equal([[37, 38, 39, 40], [1, 2, 3, 4]], windows);
        Assert.Equal(Enumerable.Range(5, 32), Unread(plan).Order());
        Assert.Equal(4, plan.After.Calls.Length);
    }

    [Fact]
    public async Task Each_night_reads_that_days_entry_while_the_backlog_runs_out()
    {
        var book = await Book(30);
        var firstRead = new Dictionary<int, int>();
        var oldest = 0;
        var night = 0;
        for (HashSet<int> left = [1]; left.Count > 0; await Live(1))
        {
            Assert.True(++night <= 30, "The backlog stopped shrinking.");
            Propose(2);
            var (plan, _) = await Dream(book, Both);
            left = Unread(plan);
            Assert.DoesNotContain(_days, left);
            foreach (var day in Enumerable.Range(1, _days).Except(left)) firstRead.TryAdd(day, night);
            // Whatever a night read stays read, across a restart too.
            Assert.DoesNotContain(left, firstRead.ContainsKey);
            Assert.True(left.Count == 0 || left.Min() > oldest);
            oldest = left.Count == 0 ? oldest : left.Min();
            Assert.True(await Journal.ApplyAsync(plan));
            Restart();
        }
        Assert.Equal(Enumerable.Range(1, firstRead.Count), firstRead.Keys.Order());
    }

    [Fact]
    public async Task A_new_entry_keeps_its_nearest_read_neighbours_and_a_citation_names_the_dated_original()
    {
        var book = await Book(30);
        // Everything is read before the lantern breaks, and only one read entry shares that word.
        await Notes.AddAsync("note", "day 31 lantern mended", taskKey: "t", scope: "s");
        _days = 31;
        Propose();
        Assert.True(await Journal.ApplyAsync((await Dream(book, Both with { WindowSize = 40 })).Plan));
        _now = _now.AddDays(9);
        await Notes.AddAsync("note", "day 32 lantern broke", taskKey: "t", scope: "s");
        _provider.Replies.Enqueue(new("""
            {"changes":[{"kind":"link","text":"Lantern","use":"Check the mend","evidence":[{"source":1},{"source":2}]}]}
            """, ProviderVerdict.Ok));
        var (plan, windows) = await Dream(book, Both with { WindowSize = 2 });
        Assert.Equal([[31, 32]], windows);
        var cited = Assert.Single(plan.After.Changes).Evidence;
        Assert.Equal(["day 31 lantern mended", "day 32 lantern broke"], cited.Select(e => e.Quote));
        foreach (var evidence in cited)
        {
            var source = plan.Before.Sources.Single(s => s.Key == evidence.Key);
            Assert.Equal((source.Text, source.CreatedAt, source.Revision), (evidence.Quote, evidence.CreatedAt, evidence.Revision));
        }
        Assert.Equal(TimeSpan.FromDays(9), cited[1].CreatedAt - cited[0].CreatedAt);
        Assert.True(await Journal.ApplyAsync(plan));
    }

    [Fact]
    public async Task With_room_for_one_window_the_ends_take_turns_across_restart_and_undo()
    {
        var book = await Book(40);
        var one = Both with { MaxCalls = 2 };
        Propose();
        var (first, newest) = await Dream(book, one);
        Assert.Equal([[37, 38, 39, 40]], newest);
        Assert.True(await Journal.ApplyAsync(first));
        Restart();
        await Live(1);
        Propose();
        var (second, oldest) = await Dream(book, one);
        Assert.Equal(1, Assert.Single(oldest)[0]);
        Assert.Contains(41, Unread(second));
        Assert.True(await Journal.ApplyAsync(second));
        Propose();
        Assert.Contains(41, Assert.Single((await Dream(book, one)).Windows));
        Assert.True(await Journal.UndoAsync(book, second.After.Id, (await Journal.ReadAsync(book)).Revision));
        Propose();
        Assert.Equal(oldest, (await Dream(book, one)).Windows);
    }

    [Fact]
    public async Task An_end_the_call_limit_cut_short_goes_first_in_the_next_dream()
    {
        var book = await Book(40);
        var three = Both with { MaxCalls = 3 };
        Propose(2);
        var (cut, windows) = await Dream(book, three);
        Assert.Equal(2, windows.Length);
        Assert.Contains(1, Unread(cut));
        Assert.True(await Journal.ApplyAsync(cut));
        Propose(2);
        Assert.Equal(1, (await Dream(book, three)).Windows[0][0]);
    }

    [Fact]
    public async Task An_end_that_never_answers_cannot_hold_the_other_back()
    {
        var book = await Book(40);
        var one = Both with { MaxCalls = 2 };
        _provider.Replies.Enqueue(new("", ProviderVerdict.Refused));
        _provider.Replies.Enqueue(new("", ProviderVerdict.Refused));
        var (failed, _) = await Dream(book, one with { MaxCalls = 1 });
        Assert.Equal(40, failed.After.SkippedSources);
        Assert.False(await Journal.ApplyAsync(failed));
        Assert.True(await Journal.KeepProgressAsync(failed));
        _provider.Replies.Clear();
        Propose();
        var (next, windows) = await Dream(book, one);
        Assert.Equal(1, Assert.Single(windows)[0]);
        Assert.Contains(40, Unread(next));
    }

    [Theory]
    [InlineData(DreamRecipe.Incremental)]
    [InlineData(DreamRecipe.Incremental | DreamRecipe.BothEnds)]
    public async Task A_dream_with_nothing_to_approve_can_still_keep_its_progress(DreamRecipe recipe)
    {
        var book = await Book(20);
        var options = Both with { Recipe = recipe, MaxCalls = 2 };
        Propose();
        Assert.True(await Journal.ApplyAsync((await Dream(book, options)).Plan));
        var before = await Journal.ReadAsync(book);
        Decline();
        Decline();
        var (idle, windows) = await Dream(book, options);
        Assert.False(await Journal.ApplyAsync(idle));
        Decline();
        Decline();
        Assert.Equal(windows, (await Dream(book, options)).Windows);

        Assert.True(await Journal.KeepProgressAsync(idle));
        Assert.False(await Journal.KeepProgressAsync(idle));
        var kept = await Journal.ReadAsync(book);
        Assert.Equal(before.Entries.Select(e => e.Text), kept.Entries.Select(e => e.Text));
        Assert.Equal(before.Active!.Outputs.Select(c => c.Key), kept.Active!.Outputs.Select(c => c.Key));
        Decline();
        Decline();
        // What it read may come back as a neighbour, never as new.
        var (next, onward) = await Dream(book, options);
        Assert.NotEqual(windows[0], onward[0]);
        Assert.True(Unread(next).Count < kept.Active.Deferred.Length);
        Assert.Subset(kept.Active.Deferred.ToHashSet(), next.After.Deferred.ToHashSet());

        Assert.True(await Journal.UndoAsync(book, idle.After.Id, kept.Revision));
        Assert.Equal(before.Active.Id, (await Journal.ReadAsync(book)).Active!.Id);
    }

    [Fact]
    public async Task A_declined_dream_keeps_its_progress_and_none_of_its_proposals()
    {
        var book = await Book(12);
        Propose(2);
        var (plan, _) = await Dream(book, Both);
        Assert.Equal(2, plan.After.Changes.Length);
        await Notes.UpdateAsync(1, content: "day 1 rode");
        Assert.False(await Journal.KeepProgressAsync(plan));
        await Notes.UpdateAsync(1, content: "day 1 walked");
        Propose(2);
        (plan, _) = await Dream(book, Both);
        Assert.True(await Journal.KeepProgressAsync(plan));
        var active = (await Journal.ReadAsync(book)).Active!;
        Assert.Empty(active.Outputs);
        Assert.Equal(4, active.Deferred.Length);
        Assert.False(await Journal.KeepProgressAsync(await Journal.DreamAsync(book)));
    }

    [Fact]
    public async Task A_pass_without_a_model_leaves_the_backlog_and_the_turn_to_the_next_dream()
    {
        var book = await Book(20);
        await Notes.AddAsync("note", "day 21 walked", taskKey: "t", scope: "s");
        await Notes.AddAsync("note", "day 21 walked", taskKey: "t", scope: "s");
        Propose();
        Assert.True(await Journal.ApplyAsync((await Dream(book, Both with { MaxCalls = 2 })).Plan));
        var merges = await Journal.DreamAsync(book);
        Assert.Equal("merge", Assert.Single(merges.After.Changes).Kind);
        Assert.Equal(18, merges.After.SkippedSources);
        Assert.True(await Journal.ApplyAsync(merges));
        Propose();
        Assert.Equal(1, Assert.Single((await Dream(book, Both with { MaxCalls = 2 })).Windows)[0]);
    }

    [Fact]
    public async Task A_verdict_between_two_dreams_keeps_the_turn()
    {
        var book = await Book(20);
        var one = Both with { MaxCalls = 2 };
        _provider.Checker.Replies.Enqueue(new("""
            {"checks":[{"id":1,"support":[[]],"contradicts":false,"misattributed":false,"kept":[]}]}
            """, ProviderVerdict.Ok));
        Propose();
        Assert.True(await Journal.ApplyAsync((await Dream(book, one)).Plan));
        var snapshot = await Journal.ReadAsync(book);
        Assert.True(await Journal.ApplyAsync(snapshot.Review(Assert.Single(snapshot.Intuitions).Claim.Key, DreamFeedback.Confirmed, "Seen")));
        Propose();
        Assert.Equal(1, Assert.Single((await Dream(book, one)).Windows)[0]);
    }
}
