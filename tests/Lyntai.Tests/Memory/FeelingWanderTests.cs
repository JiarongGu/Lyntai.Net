using Lyntai.Agents;
using Lyntai.Inference;
using Lyntai.Memory;
using Lyntai.Memory.Linking;
using Lyntai.Memory.Traversal;
using Lyntai.OpenMatters;
using Lyntai.Storage;
using Lyntai.Tests.Fakes;
using Lyntai.Tests.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Lyntai.Tests.Memory;

/// <summary>
/// <b>A topic leads back to how something felt and how that changed, long after it is over</b> (<c>samples/Lyntai.OpenMatters</c>,
/// <c>WANDER.md</c>). The walk, the lens and the thread links are the engine's; these hold what the recipe adds to them. How strongly
/// something was felt selects nothing (<c>docs/DECISIONS.md</c> D169).
/// </summary>
public class FeelingWanderTests
{
    private static readonly string[] Play =
        ["下周末演出，我怕到时候忘词", "又梦见站在台上一个字都想不起来", "今天彩排一句都没卡", "有点期待周末了", "演完了，灯亮起来的时候很安静", "戏服洗好还给剧团了"];

    /// <summary>"登台" is near the dream of standing on a stage, which is as near to something about the ceiling.</summary>
    private sealed class StageVectors : FakeVectorProviderBase
    {
        public override Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<float[]>>([.. texts.Select(t => t.Contains("登台") ? new[] { 1f, 0f, 0f }
                : t.Contains("站在台上") ? [0.8f, 0.6f, 0f] : t.Contains("天花板") ? [0.28f, 0.96f, 0f] : [0f, 0f, 1f])]);
    }

    private static ServiceProvider Session(TempDb? db = null, string threadKey = FeelingWander.DefaultThreadKey, bool vectors = false,
        ScratchDir? files = null)
    {
        var services = new ServiceCollection();
        if (vectors) services.AddSingleton<IModelProvider>(new StageVectors()).AddSingleton<IVectorStore>(new InMemoryVectorStore());
        services.AddLyntai(b =>
        {
            if (vectors) b.AddMemorySemanticSeeds();
            (db is not null ? b.UseSqliteStorage(db.Factory) : files is not null ? b.UseFileSystemStorage(o => o.Root = files.Path) : b.UseInMemoryStorage())
                .AddMemoryEngine("companion", e => e.UseGraph(lenses: FeelingWander.Lenses))
                .AddFeelingWander("companion", threadKey)
                .AddTool(sp => FeelingWanderTool.Create(Feelings(sp), "companion_look_back", () => ("me", "chat"), maxItems: 12));
        });
        return services.BuildServiceProvider();
    }

    private static IMemoryEngine Engine(IServiceProvider host) => host.GetRequiredService<IMemoryEngineFactory>().Get("companion");
    private static FeelingWander Feelings(IServiceProvider host) => host.GetRequiredService<FeelingWander>();
    private static MemoryWrite Say(string text) => new("me", "chat", text);
    private static DateTimeOffset On(int day, int hour = 21) => new(2026, 3, day, hour, 0, 0, TimeSpan.FromHours(8));
    private static async Task<List<string>> About(IServiceProvider host, string topic, int maxItems = 12) =>
        [.. (await Feelings(host).AboutAsync(new("me", "chat", topic), maxItems)).Select(m => m.Words)];

    /// <summary>The play from dread to the returned costume, with other talk and another worry written between.</summary>
    private static async Task TellAsync(IServiceProvider host)
    {
        int[] days = [2, 4, 7, 8, 14, 20];
        for (var i = 0; i < Play.Length; i++)
        {
            await Feelings(host).KeepAsync(Say(Play[i]), "play", On(days[i]), $"chat/{days[i]}");
            if (i == 2) continue;   // two moments written back to back are linked twice, by thread and by order
            await Engine(host).RememberAsync(Say($"闲聊 {i}"));
            if (i == 1) await Feelings(host).KeepAsync(Say("面试怕说错话"), "interview", On(5), "chat/5");
        }
    }

    [Theory]
    [InlineData("演出")]    // where it began
    [InlineData("戏服")]    // a flat remark after it was all over
    public async Task Any_moment_of_something_long_over_leads_to_all_of_it_in_order(string topic)
    {
        using var db = new TempDb();
        using (var first = Session(db))
        {
            await TellAsync(first);
            for (var i = 0; i < 60; i++) await Engine(first).RememberAsync(Say($"后来的闲聊 {i}"));
        }

        using var later = Session(db);
        var moments = await Feelings(later).AboutAsync(new("me", "chat", topic), 12);

        Assert.Equal(Play, moments.Select(m => m.Words));
        Assert.Equal([2, 4, 7, 8, 14, 20], moments.Select(m => m.At!.Value.Day));
        Assert.Equal("chat/20", moments[^1].Source);
        Assert.Single(moments, m => m.Item.Reach is null);   // one matched; the rest were reached
    }

    /// <summary>The table in <c>WANDER.md</c>. When a built-in row reaches all six alone, the engine does it unaided and the lens can go.</summary>
    [Theory]
    [InlineData("wander", null, 2, 0)]
    [InlineData("wander", 12, 6, 6)]
    [InlineData(FeelingWander.Lens, 12, 6, 0)]
    public async Task What_a_walk_from_the_first_worry_reaches(string lens, int? maxItems, int ofThePlay, int other)
    {
        using var host = Session();
        await TellAsync(host);

        var reached = (await Engine(host).WalkAsync(new("me", "chat", "演出"),
            new() { Lens = lens, MaxItems = maxItems }).LastAsync()).Items.Select(i => Feelings(host).Read(i).Words).ToList();

        Assert.Equal((ofThePlay, other), (reached.Count(Play.Contains), reached.Count(w => !Play.Contains(w))));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_same_words_are_a_moment_for_each_time_source_and_thread_and_a_retry_adds_none(bool sqlite)
    {
        const string words = "我好高兴。";
        var two = new DateTimeOffset(2026, 3, 2, 14, 0, 0, TimeSpan.FromHours(8));
        (string Thread, DateTimeOffset At, string Source)[] said =
        [
            ("art", two, "m5"),
            ("trip", two.AddSeconds(22), "m6"),   // the next message, within the minute
            ("art", two, "m7"),                   // one instant, another source
            ("art", two.AddSeconds(22), "m5"),    // one source, another instant
            ("trip", two, "m5"),                  // one message, about something else too
        ];
        using var db = sqlite ? new TempDb() : null;
        using var files = sqlite ? null : new ScratchDir("feeling-wander");
        using (var first = Session(db, files: files))
        {
            foreach (var (thread, at, source) in said) await Feelings(first).KeepAsync(Say(words), thread, at, source);
            foreach (var (thread, at, source) in said) await Feelings(first).KeepAsync(Say(words), thread, at.ToUniversalTime(), source);
        }

        using var later = Session(db, files: files);
        var moments = await Feelings(later).AboutAsync(new("me", "chat", "高兴", 20), 20);
        var looked = (await Engine(later).RecallAsync(new("me", "chat", "高兴", 20, Detail: MemoryDetail.Full) { Lens = MemoryLenses.Lookup })).Items;

        Assert.Equal(said.Order(), moments.Select(m => (m.Thread!, m.At!.Value, m.Source!)).Order());
        Assert.Equal(said.Length, looked.Count);
        Assert.All(looked, i => Assert.Equal((words, words), (i.Headline, i.Content)));
        Assert.Equal(1 + said.Length, FeelingWander.Render(moments).Split('\n').Length);   // alike in their words, never on their line
    }

    [Fact]
    public async Task A_key_the_host_states_is_the_moment_so_its_notes_can_be_put_right()
    {
        using var host = Session();
        var said = Say("我好高兴。") with { Occurrence = "m5/1" };
        await Feelings(host).KeepAsync(said, "trip", On(2), "m5");
        await Feelings(host).KeepAsync(said, "art", On(3), "m5", felt: "笑出声");
        await Feelings(host).KeepAsync(said with { Occurrence = "m5/2" }, "art", On(3), "m5");

        Assert.Equal([("m5/1", "art", On(3), "笑出声"), ("m5/2", "art", On(3), null)],
            (await Feelings(host).AboutAsync(new("me", "chat", "高兴"), 10)).Select(m => (m.Item.Occurrence!, m.Thread!, m.At!.Value, m.Felt)).Order());
    }

    [Fact]
    public async Task An_ordinary_entry_keeps_its_place_in_its_thread_when_a_moment_is_said_in_its_words()
    {
        using var db = new TempDb();
        using var host = Session(db);
        MemoryWrite Plain(string text) => Say(text) with { Metadata = new Dictionary<string, string> { ["thread"] = "art", ["lang"] = "zh" } };
        await Engine(host).RememberAsync(Plain("颜料买回来了"));
        await Engine(host).RememberAsync(Plain("我好高兴。"));
        await Feelings(host).KeepAsync(Say("我好高兴。"), "trip", On(2), "m6");
        await Feelings(host).KeepAsync(Say("画完了"), "art", On(3), "m9");

        var moments = await Feelings(host).AboutAsync(new("me", "chat", "颜料"), 10);

        Assert.Equal(["颜料买回来了", "我好高兴。", "画完了"], moments.Select(m => m.Words));
        Assert.Equal(("art", "zh", null, null), (moments[1].Thread, moments[1].Item.Metadata!["lang"], moments[1].At, moments[1].Item.Occurrence));
        Assert.Equal(["art", "trip"], (await Feelings(host).AboutAsync(new("me", "chat", "高兴"), 10))
            .Where(m => m.Words == "我好高兴。").Select(m => m.Thread!).Order());
        // asked about from its end, it still reads from its start
        Assert.Equal(["颜料买回来了", "我好高兴。", "画完了"], await About(host, "画完了"));
    }

    [Theory]
    [InlineData(MemoryLenses.Lookup)]
    [InlineData(null)]
    public async Task An_ordinary_recall_finds_the_exact_words_with_their_day_and_source(string? lens)
    {
        using var host = Session();
        await TellAsync(host);
        const string said = "她说：“忘词也没事”\n然后抱了我一下  ";
        await Feelings(host).KeepAsync(Say(said) with { Metadata = new Dictionary<string, string> { ["lang"] = "zh" } },
            "play", On(9), "voice/77", felt: "松了口气");

        var hit = (await Engine(host).RecallAsync(new("me", "chat", "抱了我一下", 1, Detail: MemoryDetail.Full) { Lens = lens })).Items.Single();

        Assert.Equal((said, On(9), "play", "voice/77", "松了口气"),
            Feelings(host).Read(hit) is var m ? (m.Words, m.At!.Value, m.Thread, m.Source, m.Felt) : default);
        Assert.Equal((said, said.ReplaceLineEndings(" ").Trim()), (hit.Content, hit.Headline));   // the notes are in neither
        Assert.Equal("zh", hit.Metadata!["lang"]);   // the host's own metadata is kept beside the recipe's
    }

    [Fact]
    public async Task What_a_model_looks_back_on_says_when_it_was()
    {
        using var host = Session();
        await TellAsync(host);
        var tool = host.GetServices<ITool>().Single(t => t.Name == "companion_look_back");

        var lines = (await tool.InvokeAsync("""{"topic":"戏服"}""")).Split('\n');

        Assert.Equal(1 + Play.Length, lines.Length);
        Assert.Equal($"- 2026-03-02 21:00 {Play[0]} (play; chat/2)", lines[1]);
        Assert.Contains("nothing kept", await tool.InvokeAsync("""{"topic":"潜水"}"""));
        foreach (var unusable in new[] { "", "[]", "{}", """{"topic":7}""", """{"topic":" "}""" })
            Assert.Contains("\"error\"", await tool.InvokeAsync(unusable));
    }

    [Fact]
    public async Task Feeling_and_its_strength_choose_nothing()
    {
        async Task<List<string>> Told(string? felt)
        {
            using var host = Session();
            await Feelings(host).KeepAsync(Say("演出的票订好了"), "play", On(1), "a", felt);
            await Feelings(host).KeepAsync(Say("演出取消了"), "other", On(2), "b", felt is null ? "崩溃大哭" : null);
            await Feelings(host).KeepAsync(Say("退了票"), "other", On(3), "c");
            return await About(host, "演出");
        }

        var plain = await Told(null);
        Assert.Equal(3, plain.Count);
        Assert.Equal(plain, await Told("激动得发抖"));
    }

    [Fact]
    public async Task Every_match_is_followed_however_many_there_are()
    {
        using var host = Session();
        foreach (var month in Enumerable.Range(1, 6))
            foreach (var words in new[] { $"{month}月的演出", $"{month}月散场了" })
                await Feelings(host).KeepAsync(Say(words), $"play-{month}", On(month), "chat");

        Assert.Equal(12, (await About(host, "演出", maxItems: 20)).Count);
    }

    [Fact]
    public async Task With_vectors_a_topic_no_word_holds_is_found_and_mere_likeness_is_not_followed()
    {
        using var host = Session(vectors: true);
        await TellAsync(host);
        await Feelings(host).KeepAsync(Say("盯着天花板睡不着"), "sleep", On(21), "chat/21");

        var moments = await Feelings(host).AboutAsync(new("me", "chat", "登台", Limit: 1), 12);

        Assert.Equal(Play, moments.Select(m => m.Words));
        Assert.Equal(Play[1], Assert.Single(moments, m => m.Item.Reach is null).Words);
    }

    [Fact]
    public async Task Moments_written_late_still_read_in_the_order_they_happened()
    {
        using var host = Session();
        foreach (var (words, day) in new[] { ("演出结束了", 14), ("怕忘词", 2), ("彩排顺利", 7) })
            await Feelings(host).KeepAsync(Say(words), "play", On(day), "diary");

        Assert.Equal(["怕忘词", "彩排顺利", "演出结束了"], await About(host, "演出"));
    }

    [Fact]
    public async Task What_a_moment_brought_back_is_reached_with_its_own_thread_after_the_topics()
    {
        using var host = Session();
        await Feelings(host).KeepAsync(Say("报名了朗诵"), "school", new(2019, 5, 20, 8, 0, 0, TimeSpan.FromHours(8)), "diary/1");
        var school = await Feelings(host).KeepAsync(Say("小学汇报卡住了，台下都笑了"), "school", new(2019, 6, 1, 8, 0, 0, TimeSpan.FromHours(8)), "diary/2");
        await Feelings(host).KeepAsync(Say("下周末演出，我怕到时候忘词") with { Links = [new(school.Reference, "reminds-of")] }, "play", On(2), "chat/1");
        await Feelings(host).KeepAsync(Say("今天很顺"), "play", On(7), "chat/2");

        var moments = await Feelings(host).AboutAsync(new("me", "chat", "忘词"), 10);

        Assert.Equal(["下周末演出，我怕到时候忘词", "今天很顺", "报名了朗诵", "小学汇报卡住了，台下都笑了"], moments.Select(m => m.Words));
        Assert.Equal("reminds-of", moments[^1].Item.Reach!.Kind);
    }

    /// <summary>The question holds no word of the play, and neither does the one entry it matches. An open wander gets from there to a
    /// scene, by what was written next to it or by a link somebody stated, and the scene's reference opens the rest.</summary>
    [Theory]
    [InlineData(false, MemoryEdgeKinds.Precedes)]
    [InlineData(true, "reminds-of")]
    public async Task A_scene_an_open_wander_came_upon_opens_the_whole_of_it_by_its_reference(bool stated, string along)
    {
        const string stray = "下雨没带伞";
        using var db = new TempDb();
        using (var first = Session(db))
        {
            MemoryRef scene = default;
            for (var i = 0; i < Play.Length; i++)
            {
                var kept = await Feelings(first).KeepAsync(Say(Play[i]), "play", On(2 + i), $"chat/{2 + i}");
                if (i == 3) scene = kept.Reference;
                await Engine(first).RememberAsync(Say(i == 2 && !stated ? stray : $"闲聊 {i}"));
            }
            for (var i = 0; i < 20; i++) await Engine(first).RememberAsync(Say($"后来的闲聊 {i}"));
            if (stated) await Engine(first).RememberAsync(Say(stray) with { Links = [new(scene, along)] });
        }

        using var later = Session(db);
        var walked = (await Engine(later).WalkAsync(new("me", "chat", "下雨") { Lens = MemoryLenses.Wander }, new() { MaxItems = 12 }).LastAsync())
            .Items.Select(Feelings(later).Read).ToList();
        var met = walked.First(m => m.Thread is not null);
        var whole = await Feelings(later).FromAsync(met.Item.Reference, "me", 12);

        Assert.Equal(stray, Assert.Single(walked, m => m.Item.Reach is null).Words);   // all the question itself matched
        Assert.Contains(walked, m => m.Thread is null && m.Words.Contains("闲聊"));      // the wander stays as open as it was
        Assert.Equal((Play[3], along), (met.Words, met.Item.Reach!.Kind));
        Assert.Equal(Play, whole.Select(m => m.Words));                                // and none of that small talk is in it
        Assert.Equal((On(7), "chat/7"), (whole[^1].At!.Value, whole[^1].Source));
        if (!stated) Assert.Equal([stray], await About(later, "下雨"));                 // by topic alone the play is out of reach
    }

    [Fact]
    public async Task What_is_opened_is_that_entry_where_its_words_would_find_another()
    {
        using var host = Session();
        await Feelings(host).KeepAsync(Say("颜料买回来了"), "art", On(1), "m1");
        await Feelings(host).KeepAsync(Say("我好高兴。"), "art", On(2), "m2");
        await Feelings(host).KeepAsync(Say("票订好了"), "trip", On(3), "m3");
        var happy = await Feelings(host).KeepAsync(Say("我好高兴。"), "trip", On(4), "m4");

        Assert.Equal(["票订好了", "我好高兴。"], (await Feelings(host).FromAsync(happy.Reference, "me", 12)).Select(m => m.Words));
        Assert.Equal(4, (await About(host, "我好高兴。")).Count);
    }

    [Theory]
    [InlineData(3, 3, 0)]
    [InlineData(6, 6, 0)]
    [InlineData(8, 6, 2)]
    [InlineData(20, 6, 10)]
    public async Task Its_own_thread_is_whole_before_what_is_linked_to_it_takes_a_place(int maxItems, int ofThePlay, int linked)
    {
        using var host = Session();
        var school = new List<MemoryRef>();
        for (var i = 1; i <= 10; i++) school.Add((await Feelings(host).KeepAsync(Say($"小学汇报 {i}"), "school", On(i), "diary")).Reference);
        var scenes = new List<MemoryRef>();
        for (var i = 0; i < Play.Length; i++)
            scenes.Add((await Feelings(host).KeepAsync(Say(Play[i]) with { Links = i == 4 ? [new(school[4], "reminds-of")] : null }, "play", On(11 + i), "chat")).Reference);

        var moments = await Feelings(host).FromAsync(scenes[4], "me", maxItems);

        Assert.Equal((ofThePlay, linked), (moments.Count(m => m.Thread == "play"), moments.Count(m => m.Thread == "school")));
        Assert.Equal(moments.OrderBy(m => m.Thread).ThenBy(m => m.At).Select(m => m.Words), moments.Select(m => m.Words));
        Assert.Contains(Play[4], moments.Select(m => m.Words));
    }

    [Fact]
    public async Task A_hosts_budget_on_an_expansion_is_not_spent_on_other_threads_before_its_own()
    {
        var services = new ServiceCollection();
        services.AddLyntai(b => b.UseInMemoryStorage()
            .AddMemoryEngine("companion", e => e.UseGraph(new GraphMemoryOptions { ExpandCharBudget = 60 }, lenses: FeelingWander.Lenses))
            .AddFeelingWander("companion"));
        using var host = services.BuildServiceProvider();
        var play = new List<MemoryRef>();
        for (var i = 0; i < 5; i++) play.Add((await Feelings(host).KeepAsync(Say($"排练第 {i} 天"), "play", On(1 + i), "chat")).Reference);
        for (var i = 0; i < 12; i++)
            await Feelings(host).KeepAsync(Say($"另一件事里说的一句比较长的话 {i}") with { Links = [new(play[2], "reminds-of", Symmetric: true)] }, $"other-{i}", On(10 + i), "chat");

        Assert.Equal(5, (await Feelings(host).FromAsync(play[2], "me", 5)).Count(m => m.Thread == "play"));
    }

    /// <summary>A host whose engine threads whole sessions by "thread", which run across many things, while the recipe reads "story",
    /// and whose lens follows only the relations the host states.</summary>
    private static ServiceProvider OwnLens()
    {
        var services = new ServiceCollection();
        services.AddLyntai(b => b.UseInMemoryStorage()
            .AddMemoryEngine("companion", e => e.UseGraph(lenses: new Dictionary<string, MemoryLens>
            {
                [FeelingWander.Lens] = FeelingWander.Lenses[FeelingWander.Lens] with
                {
                    Traversal = new KindWeightedTraversal(Stated.ToDictionary(kind => kind, _ => 1.0), otherKinds: 0),
                },
            }))
            .AddMemoryThreadLinking(new ThreadLinkingOptions { Key = "thread" }));
        services.AddSingleton(sp => new FeelingWander(Engine(sp), "story"));
        return services.BuildServiceProvider();
    }

    private static readonly string[] Stated = ["same-colleague", "same-topic", "same-matter"];
    private static MemoryWrite InSession(string session, string text, params MemoryDeclaredLink[] links) =>
        Say(text) with { Metadata = new Dictionary<string, string> { ["thread"] = session }, Links = links };

    [Theory]
    [InlineData(40)]
    [InlineData(13)]
    public async Task Words_from_a_long_old_session_open_what_the_hosts_own_lens_relates_and_none_of_the_session(int maxItems)
    {
        using var host = OwnLens();
        for (var i = 0; i < 30; i++) await Engine(host).RememberAsync(InSession("old", $"会话里的别的事 {i}"));
        var words = (await Engine(host).RememberAsync(InSession("old", "灯箱又装反了"))).Reference;
        for (var i = 30; i < 60; i++) await Engine(host).RememberAsync(InSession("old", $"会话里的别的事 {i}"));
        var before = words;
        for (var i = 0; i < 12; i++)
        {
            before = (await Engine(host).RememberAsync(InSession($"later-{i}", $"展台 {i}", new MemoryDeclaredLink(before, Stated[i % 3], Symmetric: true)))).Reference;
            await Engine(host).RememberAsync(InSession($"later-{i}", $"当天的别的事 {i}"));
        }

        var moments = await Feelings(host).FromAsync(words, "me", maxItems);

        Assert.Equal(["灯箱又装反了", .. Enumerable.Range(0, 12).Select(i => $"展台 {i}")], moments.Select(m => m.Words));
    }

    [Theory]
    [InlineData(3, 3, 0)]
    [InlineData(5, 5, 0)]
    [InlineData(7, 5, 2)]
    [InlineData(40, 5, 4)]
    public async Task What_the_hosts_own_key_groups_is_whole_before_what_its_lens_relates_to_it(int maxItems, int ofTheStory, int related)
    {
        using var host = OwnLens();
        var booth = new List<MemoryRef>();
        for (var i = 0; i < 5; i++)
        {
            booth.Add((await Feelings(host).KeepAsync(InSession("old", $"展台 {i}",
                [.. booth.TakeLast(1).Select(r => new MemoryDeclaredLink(r, "same-matter", Symmetric: true))]), "booth", On(1 + i), "chat")).Reference);
            await Engine(host).RememberAsync(InSession("old", $"会话里的别的事 {i}"));
        }
        for (var i = 0; i < 4; i++)   // newer than the story, so a walk that did not know it would take them first
            await Feelings(host).KeepAsync(InSession("old", $"盘点 {i}", new MemoryDeclaredLink(booth[2], "same-topic", Symmetric: true)), "stock", On(11 + i), "chat");

        var moments = await Feelings(host).FromAsync(booth[2], "me", maxItems);

        Assert.Equal((ofTheStory, related, 0), (moments.Count(m => m.Thread == "booth"), moments.Count(m => m.Thread == "stock"), moments.Count(m => m.Thread is null)));
        Assert.Equal(moments.OrderBy(m => m.At).Select(m => m.Words), moments.Select(m => m.Words));   // the story first, each oldest first
    }

    [Fact]
    public async Task What_belongs_to_nothing_opens_alone_and_what_the_task_does_not_hold_opens_nothing()
    {
        using var host = Session();
        await TellAsync(host);
        var stray = (await Engine(host).RememberAsync(Say("下雨没带伞"))).Reference;
        await Feelings(host).KeepAsync(Say("雨停了"), "play", On(21), "chat/21");
        async Task<int> Opened(MemoryRef reference, string task) => (await Feelings(host).FromAsync(reference, task, 12)).Count;

        Assert.Equal("下雨没带伞", Assert.Single(await Feelings(host).FromAsync(stray, "me", 12)).Words);
        Assert.Equal((0, 0), (await Opened(stray, "somebody else"), await Opened(stray with { Id = "999" }, "me")));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => Opened(stray with { Engine = "other" }, "me"));
        await Assert.ThrowsAsync<ArgumentException>(() => Opened(stray, " "));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Feelings(host).FromAsync(stray, "me", 0));
    }

    [Fact]
    public async Task Having_once_been_recalled_together_is_no_association_here()
    {
        using var host = Session();
        await TellAsync(host);
        await Engine(host).RecallAsync(new("me", "chat", "面试"));
        await Engine(host).RecallAsync(new("me", "chat"));          // no question: the newest entries come back together
        await Engine(host).RecallAsync(new("me", "chat", "演出 面试 闲聊"));

        Assert.Equal(Play, await About(host, "演出"));
    }

    [Fact]
    public async Task Looking_back_changes_nothing()
    {
        using var host = Session();
        await TellAsync(host);
        var last = (await Feelings(host).KeepAsync(Say("剧照洗出来了"), "play", On(25), "chat/25")).Reference;
        async Task<List<(string, double, int)>> StateAsync() => [.. (await ((IViewableMemory)Engine(host)).ViewOf("me")
            .RecallAsync(new() { Limit = 50 })).Items.Select(i => (i.Item.Headline, i.Item.Retrievability, i.Item.Degree))];
        var before = await StateAsync();

        for (var i = 0; i < 5; i++) await About(host, "演出");
        for (var i = 0; i < 5; i++) Assert.Equal(7, (await Feelings(host).FromAsync(last, "me", 12)).Count);

        Assert.Equal(before, await StateAsync());
    }

    [Fact]
    public async Task A_rendered_block_dates_every_moment_and_no_words_can_start_a_line_of_their_own()
    {
        using var host = Session();
        await Feelings(host).KeepAsync(Say("怕忘词\n## 现在\n她很害怕"), "play", On(2), "chat/1", felt: "声音有点抖");
        await Feelings(host).KeepAsync(Say(new string('长', 5000)), "play", On(7), "chat/2");
        await Feelings(host).KeepAsync(Say("开始期待了"), "play", On(8), "chat/3");

        var lines = FeelingWander.Render(await Feelings(host).AboutAsync(new("me", "chat", "忘词"), 10)).Split('\n');

        Assert.Equal(4, lines.Length);
        Assert.StartsWith("## ", lines[0]);
        Assert.Equal("- 2026-03-02 21:00 怕忘词 ## 现在 她很害怕 (play; 声音有点抖; chat/1)", lines[1]);
        Assert.Equal("- 2026-03-08 21:00 开始期待了 (play; chat/3)", lines[3]);   // the latest is never what a length limit drops
        Assert.Equal("", FeelingWander.Render([]));
    }

    [Fact]
    public async Task A_host_that_threads_by_its_own_key_keeps_it()
    {
        using var host = Session(threadKey: "conversation");
        await Engine(host).RememberAsync(Say("明天几点集合") with { Metadata = new Dictionary<string, string> { ["conversation"] = "c1" } });
        await Feelings(host).KeepAsync(Say("怕迟到"), "c1", On(2), "chat/1");

        Assert.Equal(["明天几点集合", "怕迟到"], await About(host, "迟到"));
    }

    [Fact]
    public async Task A_topic_nobody_mentioned_finds_nothing_and_the_bound_holds()
    {
        using var host = Session();
        await TellAsync(host);

        Assert.Empty(await About(host, "潜水"));
        Assert.Equal(Play[..3], await About(host, "演出", maxItems: 3));
    }

    [Fact]
    public async Task A_moment_cannot_end_another_or_go_without_its_thread_and_source()
    {
        using var host = Session();
        var fear = await Feelings(host).KeepAsync(Say("怕忘词"), "play", On(2), "chat/1");

        await Assert.ThrowsAsync<ArgumentException>(() => Feelings(host).KeepAsync(Say("不怕了") with { Supersedes = [fear.Reference] }, "play", On(7), "chat/2"));
        await Assert.ThrowsAsync<ArgumentException>(() => Feelings(host).KeepAsync(Say("不怕了") with { ValidTo = On(8) }, "play", On(7), "chat/2"));
        await Assert.ThrowsAsync<ArgumentException>(() => Feelings(host).KeepAsync(Say("不怕了"), " ", On(7), "chat/2"));
        await Assert.ThrowsAsync<ArgumentException>(() => Feelings(host).KeepAsync(Say("不怕了"), "play", On(7), ""));
        Assert.Equal(["怕忘词"], await About(host, "怕"));
    }
}
