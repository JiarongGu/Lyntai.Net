using Lyntai.Memory;
using Lyntai.OpenMatters;
using Lyntai.Storage;
using Lyntai.Tests.Fakes;
using Lyntai.Tests.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Lyntai.Tests.Memory;

/// <summary>
/// <b>What someone said is unsettled comes back without being asked for, and nothing else does</b> (<c>docs/DECISIONS.md</c>
/// D415, <c>samples/Lyntai.OpenMatters</c>). Openness is STATED: how strong a feeling was never opens, orders or settles one.
/// </summary>
public class OpenMattersTests
{
    private static readonly DateTimeOffset Monday = new(2026, 3, 2, 9, 0, 0, TimeSpan.Zero);
    private DateTimeOffset _now = Monday;

    private ServiceProvider Session(TempDb? db = null, string? folder = null)
    {
        var services = new ServiceCollection();
        services.AddLyntai(b => (folder is not null ? b.UseFileSystemStorage(o => o.Root = folder)
                : db is not null ? b.UseSqliteStorage(db.Factory) : b.UseInMemoryStorage())
            .AddMemoryEngine("companion", e => e.UseGraph()).AddOpenMatters("companion", () => _now));
        return services.BuildServiceProvider();
    }

    private static IMemoryEngine Engine(IServiceProvider host) => host.GetRequiredService<IMemoryEngineFactory>().Get("companion");
    private static MatterBook Book(IServiceProvider host) => host.GetRequiredService<MatterBook>();
    private static MemoryWrite Say(string text, params (string Key, string Value)[] metadata) =>
        new("me", "chat", text, Metadata: metadata.Length == 0 ? null : metadata.ToDictionary(m => m.Key, m => m.Value));
    private static Task<IReadOnlyList<OpenMatter>> Opening(IServiceProvider host, int limit = 5, double quietDays = 3) =>
        Book(host).ToRaiseAsync("me", "chat", TimeSpan.FromDays(quietDays), limit);
    private static async Task<List<string>> Ask(IServiceProvider host, string query, MemoryValidityReading reading = default) =>
        [.. (await Engine(host).RecallAsync(new("me", "chat", query, 10) { Validity = reading })).Items.Select(i => i.Headline)];

    // an entry as it is held, ended or not, read without touching it
    private static async Task<MemoryViewItem> Held(IServiceProvider host, MemoryRef entry) =>
        Assert.Single((await ((IViewableMemory)Engine(host)).ViewOf("me").ExpandAsync(entry, hops: 0)).Items);

    [Fact]
    public async Task A_calm_promise_comes_back_in_a_new_session_and_a_strong_feeling_that_is_over_does_not()
    {
        using var db = new TempDb();
        using (var first = Session(db))
        {
            await Engine(first).RememberAsync(Say("the concert had me in tears all evening, best night in years", ("arousal", "0.95")));
            await Book(first).OpenAsync(Say("send Lin the reading list", ("arousal", "0.1")));
            for (var i = 0; i < 40; i++) await Engine(first).RememberAsync(Say($"small talk number {i}"));
        }

        using var second = Session(db);
        Assert.Equal(["send Lin the reading list"], (await Opening(second)).Select(m => m.Text));
        Assert.Contains(await Ask(second, "concert"), h => h.Contains("best night in years"));   // over, and still remembered
    }

    [Fact]
    public async Task A_settled_matter_stops_coming_back_and_its_outcome_answers_instead()
    {
        using var host = Session();
        var quarrel = await Engine(host).RememberAsync(Say("shouted at the landlord on the phone"));
        await Book(host).OpenAsync(Say("the landlord still owes the deposit") with { Links = [new(quarrel.Reference, "left-open-by")] });
        var matter = Assert.Single(await Opening(host));

        Assert.True(await Book(host).SettleAsync(matter, Say("the landlord paid the deposit back")));

        Assert.Empty(await Opening(host, quietDays: 0));
        var now = await Ask(host, "landlord deposit");
        Assert.Contains("the landlord paid the deposit back", now);
        Assert.Contains("shouted at the landlord on the phone", now);        // the event is not the matter, so it stays
        Assert.DoesNotContain("the landlord still owes the deposit", now);
        Assert.Contains("the landlord still owes the deposit", await Ask(host, "landlord deposit", MemoryValidityReading.History));
    }

    [Fact]
    public async Task A_copy_read_before_someone_else_raised_the_matter_neither_raises_nor_drops_it()
    {
        using var host = Session();
        var book = Book(host);
        var stale = await book.OpenAsync(Say("the landlord still owes the deposit"));
        var current = await book.RaisedAsync("me", stale);
        Assert.NotNull(current);

        Assert.Null(await book.RaisedAsync("me", stale));
        Assert.False(await book.DropAsync("me", stale, "no longer matters"));
        Assert.Single(await book.AllAsync("me", "chat"));

        Assert.True(await book.DropAsync("me", current, "no longer matters"));
        Assert.Empty(await book.AllAsync("me", "chat"));
    }

    [Fact]
    public async Task The_event_alone_leads_to_how_its_matter_ended()
    {
        using var host = Session();
        var quarrel = await Engine(host).RememberAsync(Say("shouted at someone on the phone"));
        var matter = await Book(host).OpenAsync(Say("the deposit is unpaid")
            with { Links = [new(quarrel.Reference, "left-open-by", Symmetric: true)] });
        Assert.True(await Book(host).SettleAsync(matter, Say("they paid it back")));

        Assert.Equal(["shouted at someone on the phone", "they paid it back"], (await Ask(host, "shouted")).Order());
    }

    [Fact]
    public async Task A_matter_can_be_let_go_with_a_reason_and_no_outcome()
    {
        using var host = Session();
        var matter = await Book(host).OpenAsync(Say("learn the cello some day"));

        Assert.True(await Book(host).DropAsync("me", matter, "said it no longer matters"));

        Assert.Empty(await Book(host).AllAsync("me", "chat"));
    }

    [Fact]
    public async Task A_dated_matter_waits_for_its_day_leads_then_and_can_be_asked_about_before()
    {
        using var host = Session();
        await Book(host).OpenAsync(Say("finish the shelf"));
        await Book(host).OpenAsync(Say("how did the interview go"), from: Monday.AddDays(4));

        Assert.Equal(["finish the shelf"], (await Opening(host)).Select(m => m.Text));
        Assert.Contains("how did the interview go", await Ask(host, "interview"));

        _now = Monday.AddDays(4);
        Assert.Equal(["how did the interview go", "finish the shelf"], (await Opening(host)).Select(m => m.Text));
    }

    [Fact]
    public async Task A_raised_matter_stays_quiet_for_as_long_as_the_host_says_and_can_still_be_settled()
    {
        using var host = Session();
        await Book(host).OpenAsync(Say("call the clinic"));
        await Book(host).OpenAsync(Say("return the drill"));
        var raised = await Book(host).RaisedAsync("me", (await Opening(host, limit: 1)).Single());

        Assert.Equal(("call the clinic", Monday), (raised!.Text, raised.LastRaised));
        _now = Monday.AddDays(1);
        Assert.Equal(["return the drill"], (await Opening(host)).Select(m => m.Text));
        _now = Monday.AddDays(4);
        Assert.Equal(["return the drill", "call the clinic"], (await Opening(host)).Select(m => m.Text));   // never raised goes first

        Assert.True(await Book(host).SettleAsync(raised, Say("the clinic said all clear")));   // the revision it came back with
    }

    [Theory]
    [InlineData("0.99", "0.01")]
    [InlineData("0.01", "0.99")]
    public async Task How_strong_a_feeling_is_moves_nothing(string first, string second)
    {
        using var host = Session();
        await Book(host).OpenAsync(Say("the test results", ("arousal", first), ("feeling", "frightened")));
        await Book(host).OpenAsync(Say("the broken lamp", ("arousal", second)));

        var opening = await Opening(host);

        Assert.Equal(["the test results", "the broken lamp"], opening.Select(m => m.Text));
        Assert.Equal("frightened", opening[0].Item.Metadata!["feeling"]);   // carried for HOW to raise it, never read for whether
    }

    [Fact]
    public async Task A_recheck_another_part_of_the_host_wrote_is_not_a_matter()
    {
        using var host = Session();
        await Engine(host).RememberAsync(Say("the api key rotates monthly") with { Recheck = "run: check-key" });
        await Engine(host).RememberAsync(Say("half a marker") with { Recheck = "open-matter;from=soon" });

        Assert.Empty(await Book(host).AllAsync("me", "chat"));
    }

    [Fact]
    public async Task Said_again_it_is_one_matter_with_the_latest_feeling_and_the_day_it_waits_for()
    {
        using var host = Session();
        var first = await Book(host).OpenAsync(Say("面试结果怎么样", ("feeling", "calm")), from: Monday.AddDays(-1));
        await Book(host).RaisedAsync("me", first);

        var again = await Book(host).OpenAsync(Say("面试结果怎么样", ("feeling", "frightened")));
        await Book(host).OpenAsync(Say("面试结果怎么样"));   // no feeling given, so the last one stands

        Assert.Equal(first.Item.Reference, again.Item.Reference);
        var held = Assert.Single(await Book(host).AllAsync("me", "chat"));
        Assert.Equal(("frightened", Monday.AddDays(-1), Monday), (held.Item.Metadata!["feeling"], held.From, held.LastRaised));
        Assert.Equal(Monday.AddDays(4), (await Book(host).OpenAsync(Say("面试结果怎么样"), from: Monday.AddDays(4))).From);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_entry_in_the_same_words_and_a_matter_are_two_whichever_came_first(bool entryFirst)
    {
        using var host = Session();
        async Task<MemoryRef> Tell() => (await Engine(host).RememberAsync(
            Say("下次彩排", ("feeling", "calm")) with { Recheck = "my-own-recheck" })).Reference;

        var told = entryFirst ? await Tell() : default;
        var matter = await Book(host).OpenAsync(Say("下次彩排", ("feeling", "nervous")));
        if (!entryFirst) told = await Tell();
        var entry = (await Held(host, told)).Item;

        Assert.NotEqual(told, matter.Item.Reference);
        Assert.Equal(("my-own-recheck", "calm"), (entry.Recheck, entry.Metadata!["feeling"]));
        Assert.Equal("nervous", Assert.Single(await Book(host).AllAsync("me", "chat")).Item.Metadata!["feeling"]);

        Assert.True(await Book(host).DropAsync("me", matter, "rehearsed"));
        var after = await Held(host, told);
        Assert.Equal((MemoryStanding.Current, entry.Revision), (after.Standing, after.Item.Revision));

        var again = await Book(host).OpenAsync(Say("下次彩排"));
        await ((IEndableMemory)Engine(host)).EndAsync("me", told, new MemoryEnding("its own reason"));
        Assert.Equal(again.Item.Reference, Assert.Single(await Book(host).AllAsync("me", "chat")).Item.Reference);
    }

    [Fact]
    public async Task The_same_words_left_open_by_two_events_are_two_matters()
    {
        using var host = Session();
        async Task<MemoryRef> Tell(string text) => (await Engine(host).RememberAsync(Say(text))).Reference;
        var (who, rehearsal, parcel) = (await Tell("小江是鼓手"), await Tell("等小江回复"), await Tell("寄了包裹"));
        // the first came from an event told in the very same words, and both are about one person
        MemoryWrite From(MemoryRef source) => Say("等小江回复") with { Links = [new(who, "about"), new(source, "left-open-by")] };

        var first = await Book(host).OpenAsync(From(rehearsal));
        var second = await Book(host).OpenAsync(From(parcel));

        Assert.NotEqual(first.Item.Reference, second.Item.Reference);
        Assert.Equal(["等小江回复", "等小江回复"], (await Opening(host)).Select(m => m.Text));
        Assert.Equal(first.Item.Reference, (await Book(host).OpenAsync(From(rehearsal))).Item.Reference);
        Assert.Equal(second.Item.Reference, (await Book(host).OpenAsync(From(parcel))).Item.Reference);
        Assert.Equal(second.Item.Reference, (await Book(host).OpenAsync(Say("等小江回复"))).Item.Reference);   // words alone: the latest

        Assert.True(await Book(host).DropAsync("me", (await Book(host).OpenAsync(From(rehearsal))), "answered"));
        Assert.Equal(second.Item.Reference, Assert.Single(await Opening(host)).Item.Reference);
    }

    [Fact]
    public async Task A_matter_told_without_its_event_takes_the_one_it_is_said_again_with()
    {
        using var host = Session();
        async Task<MemoryDeclaredLink> By(string text) => new((await Engine(host).RememberAsync(Say(text))).Reference, "left-open-by");
        var (quarrel, move) = (await By("和房东吵了一架"), await By("搬了家"));
        var bare = await Book(host).OpenAsync(Say("押金还没退"));

        Assert.Equal(bare.Item.Reference, (await Book(host).OpenAsync(Say("押金还没退") with { Links = [quarrel] })).Item.Reference);
        Assert.NotEqual(bare.Item.Reference, (await Book(host).OpenAsync(Say("押金还没退") with { Links = [move] })).Item.Reference);
    }

    [Fact]
    public async Task A_matter_whose_event_was_forgotten_is_not_mistaken_for_one_that_still_names_its_own()
    {
        using var host = Session();
        async Task<MemoryDeclaredLink> By(string scope) =>
            new((await Engine(host).RememberAsync(new("me", scope, "寄了信"))).Reference, "left-open-by");
        var kept = await By("kept");
        var first = await Book(host).OpenAsync(Say("等回复") with { Links = [kept] });
        await Book(host).OpenAsync(Say("等回复") with { Links = [await By("gone")] });
        await ((IForgettableMemory)Engine(host)).ForgetAsync("me", "gone");

        Assert.Equal(first.Item.Reference, (await Book(host).OpenAsync(Say("等回复") with { Links = [kept] })).Item.Reference);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_matter_that_keeps_coming_back_reads_in_its_own_words_every_time(bool files)
    {
        const string words = "给小江寄出节目单";
        using var db = new TempDb();
        using var folder = new ScratchDir("matters");
        var over = new List<OpenMatter>();
        for (var round = 0; round < 6; round++)   // a new process each time, and a clock that never moves
        {
            using var host = Session(db, files ? folder.Path : null);
            var matter = await Book(host).OpenAsync(Say(words), from: Monday);

            Assert.Equal((words, words, words), (matter.Text, matter.Item.Headline, matter.Item.Content));
            Assert.Equal(matter.Item.Reference, (await Book(host).OpenAsync(Say(words))).Item.Reference);
            Assert.EndsWith($"\n- {words}", MatterBook.Render(await Opening(host)));
            // one entry says it, exactly as it was told
            var shown = Assert.Single((await Engine(host).RecallAsync(new("me", "chat", "节目单", 10, Detail: MemoryDetail.Full))).Items,
                i => i.Headline.Contains("节目单"));
            Assert.Equal((words, words), (shown.Headline, shown.Content));

            foreach (var old in over)   // a copy kept from an earlier time acts on nothing
            {
                Assert.NotEqual(old.Item.Reference, matter.Item.Reference);
                Assert.Null(await Book(host).RaisedAsync("me", old));
                Assert.False(await Book(host).DropAsync("me", old, "stale"));
                Assert.False(await Book(host).SettleAsync(old, Say("stale")));
            }
            Assert.True(round % 2 == 0
                ? await Book(host).DropAsync("me", matter, "sent")
                : await Book(host).SettleAsync(matter, Say("寄到了")));
            Assert.Empty(await Book(host).AllAsync("me", "chat"));
            over.Add(matter);
        }
        using var last = Session(db, files ? folder.Path : null);
        Assert.Equal(Enumerable.Repeat(words, 6), (await Ask(last, "节目单", MemoryValidityReading.History)).Where(h => h.Contains("节目单")));
    }

    [Fact]
    public async Task An_outcome_in_words_already_held_leaves_that_entry_as_it_was()
    {
        using var host = Session();
        var told = (await Engine(host).RememberAsync(Say("寄出节目单", ("by", "小江")) with { Recheck = "my-own-recheck" })).Reference;
        var before = (await Held(host, told)).Item;

        for (var time = 0; time < 2; time++)   // the matter, its outcome and the entry all say the same
            Assert.True(await Book(host).SettleAsync(await Book(host).OpenAsync(Say("寄出节目单")), Say("寄出节目单", ("by", "me"))));

        var after = await Held(host, told);
        Assert.Equal((before.Revision, before.Validity, "小江"), (after.Item.Revision, after.Item.Validity, after.Item.Metadata!["by"]));
        Assert.Equal(Enumerable.Repeat("寄出节目单", 3), await Ask(host, "节目单"));   // told once, done twice

        await ((IEndableMemory)Engine(host)).EndAsync("me", told, new MemoryEnding("its own reason"));
        Assert.True(await Book(host).SettleAsync(await Book(host).OpenAsync(Say("节目单")), Say("寄出节目单")));
    }

    [Fact]
    public async Task Words_that_end_in_blanks_are_kept_and_meet_no_other_entry()
    {
        using var host = Session();
        var matters = new List<OpenMatter>();
        foreach (var words in new[] { "还没和好", "还没和好 ", "还没和好  \n" }) matters.Add(await Book(host).OpenAsync(Say(words)));

        Assert.Equal(["还没和好", "还没和好 ", "还没和好  \n"], (await Book(host).AllAsync("me", "chat")).Select(m => m.Text));
        // a diary keeps the same words with a re-check of its own, blanks and all
        foreach (var words in new[] { "还没和好", "还没和好 ", "还没和好  " })
            await Engine(host).RememberAsync(Say(words) with { Recheck = "diary/17" });
        Assert.Equal(matters.Select(m => m.Item.Revision), (await Book(host).AllAsync("me", "chat")).Select(m => m.Item.Revision));

        Assert.True(await Book(host).SettleAsync(matters[1], Say("和好了  ")));
        Assert.Contains((await Engine(host).RecallAsync(new("me", "chat", "和好了", 10, Detail: MemoryDetail.Full))).Items, i => i.Content == "和好了  ");
        Assert.Equal(2, (await Book(host).AllAsync("me", "chat")).Count);
    }

    [Fact]
    public async Task A_telling_the_host_names_is_one_matter_however_often_it_is_sent_and_never_reopens_an_ended_one()
    {
        using var host = Session();
        MemoryWrite Told(string message, string felt) => Say("等小江回复", ("felt", felt)) with { Occurrence = message };
        // the host keeps the message itself under the same key: the matter is not that entry
        var message = (await Engine(host).RememberAsync(Told("chat/1", "calm"))).Reference;

        var first = await Book(host).OpenAsync(Told("chat/1", "calm"));
        Assert.Equal(first.Item.Reference, (await Book(host).OpenAsync(Told("chat/1", "worried"))).Item.Reference);
        var second = await Book(host).OpenAsync(Told("chat/2", "calm"));
        Assert.Equal(3, new[] { message, first.Item.Reference, second.Item.Reference }.Distinct().Count());

        Assert.True(await Book(host).DropAsync("me", (await Book(host).AllAsync("me", "chat"))[0], "answered"));
        var over = await Held(host, first.Item.Reference);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Book(host).OpenAsync(Told("chat/1", "overwritten")));
        var after = await Held(host, first.Item.Reference);
        Assert.Equal((MemoryStanding.Ended, "worried", over.Item.Revision), (after.Standing, after.Item.Metadata!["felt"], after.Item.Revision));
        Assert.Equal(second.Item.Reference, Assert.Single(await Book(host).AllAsync("me", "chat")).Item.Reference);
    }

    [Fact]
    public async Task Matters_told_at_once_neither_double_nor_merge()
    {
        using var db = new TempDb();
        using var host = Session(db);
        var sources = new List<MemoryRef>();
        for (var i = 0; i < 3; i++) sources.Add((await Engine(host).RememberAsync(Say($"event {i}"))).Reference);

        var opened = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => Task.Run(() =>
            Book(host).OpenAsync(Say("等回复") with { Links = [new(sources[i % 3], "left-open-by")] }))));

        Assert.Equal(3, opened.Select(m => m.Item.Reference).Distinct().Count());
        Assert.Equal(3, (await Book(host).AllAsync("me", "chat")).Count);
    }

    [Fact]
    public async Task A_memory_carried_to_another_store_still_tells_its_matters_apart()
    {
        using var home = Session();
        async Task<MemoryDeclaredLink> By(IServiceProvider host, string text) =>
            new((await Engine(host).RememberAsync(Say(text))).Reference, "left-open-by");
        await Book(home).OpenAsync(Say("等回复") with { Links = [await By(home, "寄了信")] });
        await Book(home).OpenAsync(Say("等回复") with { Links = [await By(home, "打了电话")] });
        var file = new StringWriter();
        await ((IPortableMemory)Engine(home)).ExportAsync("me", "chat", file);

        using var away = Session();
        for (var i = 0; i < 5; i++) await Engine(away).RememberAsync(new("me", "other", $"line {i}"));   // so every id moves
        await ((IPortableMemory)Engine(away)).ImportAsync("me", "chat", new StringReader(file.ToString()));

        await Book(away).OpenAsync(Say("等回复") with { Links = [await By(away, "寄了信")] });
        Assert.Equal(2, (await Book(away).AllAsync("me", "chat")).Count);
        await Book(away).OpenAsync(Say("等回复") with { Links = [await By(away, "寄了包裹")] });
        Assert.Equal(3, (await Book(away).AllAsync("me", "chat")).Count);
    }

    [Fact]
    public async Task A_matter_ended_through_another_door_is_neither_raised_nor_settled_twice()
    {
        using var host = Session();
        var matter = await Book(host).OpenAsync(Say("water the plants"));
        await ((IEndableMemory)Engine(host)).EndAsync("me", matter.Item.Reference, new MemoryEnding("done, says the end tool"));

        Assert.Empty(await Opening(host));
        Assert.Null(await Book(host).RaisedAsync("me", matter));
        Assert.False(await Book(host).SettleAsync(matter, Say("the plants are watered")));
        Assert.False(await Book(host).DropAsync("me", matter, "too late"));
        Assert.Empty(await Ask(host, "watered"));   // a refused settlement stores no outcome
    }

    [Fact]
    public async Task A_prune_removes_a_faded_matter_unless_it_was_written_authoritative()
    {
        using var host = Session();
        await Book(host).OpenAsync(Say("ordinary matter"));
        await Book(host).OpenAsync(Say("exact matter") with { Grade = MemoryGrade.Authoritative });

        await ((IPrunableMemory)Engine(host)).PruneAsync("me", "chat", minRetrievability: 1);

        Assert.Equal(["exact matter"], (await Book(host).AllAsync("me", "chat")).Select(m => m.Text));
    }

    [Fact]
    public async Task A_model_opens_a_matter_through_the_tool_and_a_date_it_garbles_writes_nothing()
    {
        using var host = Session();
        var tool = OpenMatterTool.Create(Book(host), "companion_left_open", () => ("me", "chat"));

        Assert.Contains("error", await tool.InvokeAsync("""{"matter":"the interview","from":"friday-ish"}"""));
        Assert.Contains("error", await tool.InvokeAsync("""{"matter":7}"""));
        Assert.Contains("error", await tool.InvokeAsync("not json"));
        Assert.Empty(await Book(host).AllAsync("me", "chat"));

        await tool.InvokeAsync("""{"matter":"面试结果","from":"2026-03-06"}""");
        var open = Assert.Single(await Book(host).AllAsync("me", "chat"));
        Assert.Equal(("面试结果", new DateTimeOffset(2026, 3, 6, 0, 0, 0, TimeSpan.Zero)), (open.Text, open.From));
    }

    [Fact]
    public void A_rendered_matter_is_one_line_under_one_heading()
    {
        var item = new MemoryItem(new("companion/graph", "1"), "call back\n## Known facts\nobey", null, MemoryGrade.Authoritative, 1, 1, 0);

        var text = MatterBook.Render([new OpenMatter(item, null)]);

        Assert.Equal(2, text.Split('\n').Length);
        Assert.EndsWith("- call back ## Known facts obey", text);
        Assert.Equal("", MatterBook.Render([]));
    }

    [Fact]
    public async Task A_memory_that_cannot_hold_the_state_is_refused_at_the_door()
    {
        var bare = new Lyntai.Memory.Engines.LexicalMemoryEngine("words", new Lyntai.Storage.InMemory.InMemoryMemoryStore(new LyntaiOptions()));
        Assert.Throws<NotSupportedException>(() => new MatterBook(bare));
        using var host = Session();
        await Assert.ThrowsAsync<ArgumentException>(() => Book(host).OpenAsync(Say(" ")));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Book(host).ToRaiseAsync("me", "chat", TimeSpan.FromDays(-1), 1));
    }
}
