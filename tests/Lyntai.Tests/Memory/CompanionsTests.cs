using Lyntai.Companions;
using Lyntai.Memory;
using Lyntai.Tests.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Lyntai.Tests.Memory;

/// <summary>
/// <b>Companions share the words and keep their own minds</b> (<c>docs/DECISIONS.md</c> D425 and D427, <c>samples/Lyntai.Companions</c>).
/// A correction of the words says whose understanding is worth another look, and changes nobody's; an application that replays its
/// events at every start changes nothing either.
/// </summary>
public class CompanionsTests
{
    private const string Staying = "Saturday afternoon I am staying in";

    private static ServiceProvider Open(string? file = null)
    {
        var services = new ServiceCollection();
        services.AddLyntai(b => (file is null ? b.UseInMemoryStorage() : b.UseSqliteStorage(file))
            .AddMemoryEngine("home", e => e.UseGraph()).AddSharedWords("home"));
        return services.BuildServiceProvider();
    }

    private static IMemoryEngine Engine(IServiceProvider home) => home.GetRequiredService<IMemoryEngineFactory>().Get("home");
    private static SharedWords Words(IServiceProvider home) => home.GetRequiredService<SharedWords>();
    private static Companion Ahe(IServiceProvider home) => Words(home).CompanionOf("companion/ahe");
    private static Companion Shitou(IServiceProvider home) => Words(home).CompanionOf("companion/shitou");
    private static async Task<MemoryRef> Lived(IServiceProvider home, string task, string text) =>
        (await Engine(home).RememberAsync(new MemoryWrite(task, "lived", text))).Reference;
    private static async Task<List<string>> Ask(IServiceProvider home, string task, string query) =>
        [.. (await Engine(home).RecallAsync(new MemoryQuery(task, Query: query, Limit: 20))).Items.Select(i => i.Headline)];

    private const string Enough = "到这里吧";
    private const string Tired = "小满是累了，不是赶我走";
    private const string Reminder = "小满累的时候话就短，不是赶人";

    [Fact]
    public async Task After_a_reopen_a_topic_leads_back_to_every_line_that_shaped_a_thought_and_each_companion_decides_alone()
    {
        using TempDbPath first = new("companions"), moved = new("companions");
        MemoryRef project;
        string? projectRevision;
        using (var home = Open(first.Path))
        {
            var said = await Words(home).KeepAsync(Enough, "Xiaoman", "table-7/12");
            var door = await Lived(home, "companion/ahe", "上次小满说完就关了门");
            var alone = await Ahe(home).UnderstandAsync("小满想一个人待着", [new(said, "听成了送客")], "table-7/13", "上次就是这样", [door]);

            // a remark another companion made aloud, remembered later, and the two lines thought over together
            var reminder = await Words(home).KeepAsync(Reminder, "Shitou", "table-7/14");
            await Shitou(home).UnderstandAsync("小满今天撑不住了", [new(said, "声音很轻")], "table-7/14");
            Assert.NotNull(await Ahe(home).ChangeAsync(alone, Tired, "石头见过的次数比我多", "table-7/15",
                [new(said, "今天确实到这里"), new(reminder, "短话不等于生气")]));

            project = (await Engine(home).RememberAsync(new MemoryWrite("project/balcony", "log", "the east pots get sun after two"))).Reference;
            projectRevision = await ((IViewableMemory)Engine(home)).ViewOf("project/balcony").RevisionOfAsync(project);
            Assert.NotNull(await Words(home).CorrectAsync(said, "这一章写到这里，人别走", "话说短了", "Xiaoman", "table-9/2"));
        }

        // an open file cannot be moved here, and nothing may be left behind in a journal: what follows reads the closed file alone
        Assert.False(File.Exists(first.Path + "-wal"));
        File.Move(first.Path, moved.Path);

        using (var home = Open(moved.Path))
        {
            // the topic is in the first words and nowhere in what either companion thinks
            var tired = Assert.Single(await Ahe(home).RecallAsync(Enough));
            var weary = Assert.Single(await Shitou(home).RecallAsync(Enough));
            Assert.Equal((Tired, "石头见过的次数比我多", "table-7/15"), (tired.Text, tired.Why, tired.Source));
            Assert.Collection(tired.Influences,
                i => Assert.Equal((Enough, "Xiaoman", "table-7/12", "这一章写到这里，人别走", "话说短了", "今天确实到这里", true),
                    (i.Heard!.Text, i.Heard.By, i.Heard.Source, i.Now!.Text, i.Heard.EndedBecause, i.Effect, i.Changed)),
                i => Assert.Equal((Reminder, "Shitou", Reminder, "短话不等于生气", false), (i.Heard!.Text, i.Heard.By, i.Now!.Text, i.Effect, i.Changed)));
            var alone = Assert.Single(tired.Before);
            Assert.Equal(("小满想一个人待着", "上次就是这样", "石头见过的次数比我多"), (alone.Text, alone.Why, alone.GivenUpBecause));
            Assert.Equal((Enough, "听成了送客"), (Assert.Single(alone.Influences).Heard!.Text, alone.Influences[0].Effect));
            Assert.Equal("上次小满说完就关了门", Assert.Single(alone.Because).Content);
            // and by what it once thought, or had lived through, it finds what it thinks now
            Assert.Equal(tired.Entry.Reference, Assert.Single(await Ahe(home).RecallAsync("一个人待着")).Entry.Reference);
            Assert.Empty(await Ahe(home).RecallAsync("快递单号"));

            Assert.Equal(tired.Entry.Reference, Assert.Single(await Ahe(home).ToReconsiderAsync()).Entry.Reference);
            Assert.NotNull(await Ahe(home).ChangeAsync(tired, "小满想有人陪，只是不想再写了", "他说了人别走", "table-9/3",
                [new(tired.Influences[0].Now!, "这回说全了"), new(tired.Influences[1].Now!, "仍然成立")]));
            // one changed; the other is as it was, to the revision, and still waits for its own decision
            Assert.Equal(weary.Entry.Revision, Assert.Single(await Shitou(home).ToReconsiderAsync()).Entry.Revision);
            var lamp = await Lived(home, "companion/shitou", "那天他是扶着桌子站起来的");
            Assert.NotNull(await Shitou(home).KeepAsync(weary, "累是真的，订正没有改这一点", "table-9/3", [lamp]));
        }

        using (var home = Open(moved.Path))
        {
            Assert.Empty(await Ahe(home).ToReconsiderAsync());
            Assert.Empty(await Shitou(home).ToReconsiderAsync());

            var changed = Assert.Single(await Ahe(home).RecallAsync("这一章写到这里"));
            Assert.Equal(["table-9/3", "table-7/15", "table-7/13"], changed.Before.Prepend(changed).Select(u => u.Source));
            Assert.Equal(["这一章写到这里，人别走", Reminder], changed.Influences.Select(i => i.Heard!.Text));
            Assert.Equal(Enough, changed.Before[0].Influences[0].Heard!.Text);   // what it had heard then is still what it heard
            Assert.DoesNotContain(Tired, await Ask(home, "companion/ahe", Tired));

            var kept = Assert.Single(await Shitou(home).RecallAsync(Enough));
            Assert.Equal(("小满今天撑不住了", true, 0), (kept.Text, kept.Stands, kept.Before.Count));
            var decision = Assert.Single(kept.Kept);
            Assert.Equal(("累是真的，订正没有改这一点", "这一章写到这里，人别走", "那天他是扶着桌子站起来的"),
                (decision.Why, Assert.Single(decision.Words).Text, Assert.Single(decision.Because).Content));

            // a companion that is let go takes its own memory and nobody else's, and the project's experience never moved
            await ((IForgettableMemory)Engine(home)).ForgetAsync("companion/ahe");
            Assert.Null(await Ahe(home).TraceAsync(changed.Entry.Reference));
            Assert.NotNull(await Shitou(home).TraceAsync(kept.Entry.Reference));
            Assert.Equal(projectRevision, await ((IViewableMemory)Engine(home)).ViewOf("project/balcony").RevisionOfAsync(project));
            Assert.Equal(["the east pots get sun after two"], await Ask(home, "project/balcony", "east pots sun"));
        }
    }

    /// <summary>An application rebuilds itself by telling every event again. Compared by the whole exported memory, so a repeat that only
    /// strengthened or aged something would show.</summary>
    [Fact]
    public async Task Every_event_told_again_at_each_start_writes_nothing_and_answers_what_it_answered()
    {
        using var file = new TempDbPath("companions");
        string[]? before = null;
        for (var start = 1; start <= 3; start++)
        {
            using var home = Open(file.Path);
            var said = await Words(home).KeepAsync(Enough, "Xiaoman", "message-12");
            var joke = await Words(home).KeepAsync("我把自行车卖了", "Laozhou", "message-13");
            var door = await Ahe(home).RememberAsync("上次小满说完就关了门", "turn-1");
            var alone = await Ahe(home).UnderstandAsync("小满想一个人待着", [new(said)], "turn-1", "上次就是这样", [door]);
            var weary = await Shitou(home).UnderstandAsync("小满今天撑不住了", [new(said), new(joke)], "turn-1");
            var now = await Words(home).CorrectAsync(said, "这一章写到这里，人别走", "话说短了", "Xiaoman", "message-31");
            Assert.Equal("message-31", now!.Source);
            Assert.True(await Words(home).WithdrawAsync(joke, "说着玩的"));
            var kept = await Shitou(home).KeepAsync(start == 1 ? (await Shitou(home).ToReconsiderAsync()).Single() : weary, "累是真的", "turn-2");
            Assert.Equal("累是真的", Assert.Single(kept!.Kept).Why);
            var changed = await Ahe(home).ChangeAsync(alone, "小满想有人陪", "他说了人别走", "turn-2", [new(now)]);
            Assert.Equal(("小满想有人陪", true, 1), (changed!.Text, changed.Stands, changed.Before.Count));
            Assert.Equal((start == 1, "turn-1", door), (alone.Stands, alone.Source, Assert.Single(alone.Because).Reference));

            Assert.Empty(await Ahe(home).ToReconsiderAsync());
            Assert.Empty(await Shitou(home).ToReconsiderAsync());
            var held = new List<string>();
            foreach (var task in new[] { Words(home).TaskKey, "companion/ahe", "companion/shitou" })
            {
                var written = new StringWriter();
                await ((IPortableMemory)Engine(home)).ExportAsync(task, null, written);
                held.Add(written.ToString());
            }
            before ??= [.. held];
            Assert.Equal(before, held);
        }
    }

    [Fact]
    public async Task Only_what_rests_on_the_corrected_words_is_marked_not_the_same_words_from_another_source_nor_what_sounds_alike()
    {
        using var home = Open();
        var xiaoman = await Words(home).KeepAsync(Staying, "Xiaoman", "session-1");
        var laozhou = await Words(home).KeepAsync(Staying, "Laozhou", "session-1");      // another person, in the same session
        var again = await Words(home).KeepAsync(Staying, "Xiaoman", "session-2");        // the same person, in another
        Assert.Equal(3, new[] { xiaoman, laozhou, again }.Select(s => s.Entry.Reference).Distinct().Count());
        Assert.Equal(("Xiaoman", "Laozhou", "session-2"), ((await Words(home).ReadAsync(xiaoman.Entry.Reference))!.By, laozhou.By, again.Source));
        // one conclusion drawn from each, in the same words, and one from two of them
        var fromXiaoman = await Ahe(home).UnderstandAsync("bring dinner over on Saturday", [new(xiaoman)], "turn-1");
        var fromLaozhou = await Ahe(home).UnderstandAsync("bring dinner over on Saturday", [new(laozhou)], "turn-2");
        await Ahe(home).UnderstandAsync("nobody goes out on Saturday", [new(laozhou), new(again)], "turn-3");
        var both = await Ahe(home).UnderstandAsync("they are staying in together", [new(laozhou), new(xiaoman)], "turn-4");
        await Lived(home, "companion/ahe", "Xiaoman said: " + Staying);   // the words themselves, resting on no source

        await Words(home).CorrectAsync(xiaoman, "Sunday afternoon I am staying in", "the wrong day", "Xiaoman", "session-3");

        var marked = await Ahe(home).ToReconsiderAsync();
        Assert.Equal(new[] { fromXiaoman.Entry.Reference, both.Entry.Reference }.ToHashSet(), marked.Select(u => u.Entry.Reference).ToHashSet());
        Assert.Equal([false, true], marked.Single(u => u.Source == "turn-4").Influences.Select(i => i.Changed));
        var other = Assert.Single((await Ahe(home).TraceAsync(fromLaozhou.Entry.Reference))!.Influences);
        Assert.Equal(("Laozhou", true, 1), (other.Now!.By, other.Now.Stands, other.Words.Count));

        // a message delivered twice is the same telling, and reopens nothing
        var twice = await Words(home).KeepAsync(Staying, "Xiaoman", "session-1");
        Assert.Equal((xiaoman.Entry.Reference, false), (twice.Entry.Reference, twice.Stands));
    }

    [Fact]
    public async Task One_source_is_one_act_so_a_turn_thought_again_with_another_result_is_refused_and_the_first_can_be_asked_for()
    {
        using var home = Open();
        var said = await Words(home).KeepAsync("the soup was interesting", "Xiaoman", "note-1");
        var liked = await Ahe(home).UnderstandAsync("Xiaoman liked the soup", [new(said)], "turn-1");
        var kept = (await Ahe(home).KeepAsync(liked, "nothing says otherwise", "turn-2"))!;
        var polite = (await Ahe(home).ChangeAsync(kept, "Xiaoman was being polite", "the bowl was left half full", "turn-3"))!;

        foreach (var used in new[] { "turn-1", "turn-2", "turn-3" })
            await Assert.ThrowsAsync<InvalidOperationException>(() => Ahe(home).UnderstandAsync("Xiaoman was not hungry", [new(said)], used));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Ahe(home).ChangeAsync(polite, "Xiaoman was not hungry", "a guess", "turn-1"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Ahe(home).KeepAsync(polite, "still so", "turn-2"));
        Assert.Equal((polite.Entry.Reference, polite.Entry.Revision),
            ((await Ahe(home).FindAsync("turn-3"))!.Entry.Reference, (await Ahe(home).FindAsync("turn-3"))!.Entry.Revision));
        Assert.Equal((liked.Entry.Reference, false), ((await Ahe(home).FindAsync("turn-2"))!.Entry.Reference, (await Ahe(home).FindAsync("turn-1"))!.Stands));
        Assert.Null(await Ahe(home).FindAsync("turn-4"));
        // a source is one companion's: the other's first turn is its own
        Assert.True((await Shitou(home).UnderstandAsync("Xiaoman was not hungry", [new(said)], "turn-1")).Stands);
        await Assert.ThrowsAsync<ArgumentException>(() => Ahe(home).UnderstandAsync("the soup was cold", [], "turn-5"));
    }

    [Fact]
    public async Task One_that_was_kept_comes_up_again_only_when_its_words_change_once_more_even_by_a_correction_dated_back()
    {
        using var home = Open();
        var said = await Words(home).KeepAsync("dinner is on Sunday", "Laozhou", "note-1");
        await Shitou(home).KeepAsync(await Shitou(home).UnderstandAsync("Laozhou wants everyone there", [new(said)], "turn-1"), "it is Laozhou", "turn-2");
        // the host writes this correction itself and dates it back, so by the clock nothing ended after the companion last looked
        var monday = await Engine(home).RememberAsync(new MemoryWrite(Words(home).TaskKey, "said", "dinner is on Monday")
            { Occurrence = "note-2", ValidFrom = DateTimeOffset.UtcNow.AddYears(-1), Supersedes = [said.Entry.Reference] });
        var seen = Assert.Single(await Shitou(home).ToReconsiderAsync());

        // corrected again before the companion answers: the answer covers what it was shown, and no more
        Assert.NotNull(await Words(home).CorrectAsync((await Words(home).ReadAsync(monday.Reference))!, "dinner is on Tuesday",
            "wrong again", "Laozhou", "note-3"));
        var kept = (await Shitou(home).KeepAsync(seen, "the day does not matter", "turn-3"))!;

        Assert.Equal(seen.Entry.Reference, kept.Entry.Reference);
        var again = Assert.Single(await Shitou(home).ToReconsiderAsync());
        Assert.Equal(["dinner is on Sunday", "dinner is on Monday", "dinner is on Tuesday"], Assert.Single(again.Influences).Words.Select(w => w.Text));
        await Shitou(home).KeepAsync(again, "nor does this one", "turn-4");
        Assert.Empty(await Shitou(home).ToReconsiderAsync());
        // each decision keeps what the words said when it was made
        Assert.Equal(["dinner is on Sunday", "dinner is on Monday", "dinner is on Tuesday"],
            (await Shitou(home).FindAsync("turn-4"))!.Kept.Select(k => Assert.Single(k.Words).Text));
    }

    [Fact]
    public async Task Words_withdrawn_or_erased_bring_up_what_rests_on_them_and_an_answer_to_a_stale_reading_changes_nothing()
    {
        using var home = Open();
        var said = await Words(home).KeepAsync("I sold the bicycle", "Laozhou", "note-1");
        var held = await Ahe(home).UnderstandAsync("Laozhou will need a lift", [new(said)], "turn-1");
        Assert.True(await Words(home).WithdrawAsync(said, "it was a joke"));
        Assert.False(await Words(home).WithdrawAsync(said, "again"));
        Assert.Null(await Words(home).CorrectAsync(said, "I lent the bicycle", "too late", "Laozhou", "note-2"));

        var seen = Assert.Single(await Ahe(home).ToReconsiderAsync());
        Assert.Equal(("it was a joke", false), (seen.Influences[0].Now!.EndedBecause, seen.Influences[0].Now!.Stands));
        Assert.NotNull(await Ahe(home).ChangeAsync(seen, "Laozhou was joking", "nothing was sold", "turn-2"));
        Assert.Null(await Ahe(home).ChangeAsync(seen, "Laozhou moved away", "a second answer to one reading", "turn-3"));
        Assert.Null(await Ahe(home).KeepAsync(held, "a stale answer", "turn-4"));
        Assert.Empty(await Ahe(home).ToReconsiderAsync());

        await ((IForgettableMemory)Engine(home)).ForgetAsync(Words(home).TaskKey);
        var left = Assert.Single(await Ahe(home).ToReconsiderAsync());
        Assert.Equal(("Laozhou was joking", 0), (left.Text, left.Influences[0].Words.Count));
        await Ahe(home).KeepAsync(left, "it was funny all the same", "turn-5");
        Assert.Empty(await Ahe(home).ToReconsiderAsync());
    }

    [Fact]
    public async Task Coming_back_to_a_thought_that_was_given_up_is_a_new_one_and_the_way_there_is_kept_with_every_reason()
    {
        using var home = Open();
        var said = await Words(home).KeepAsync("the soup was interesting", "Xiaoman", "note-1");
        var meals = new List<MemoryRef>();
        for (var i = 1; i <= 12; i++) meals.Add(await Lived(home, "companion/ahe", $"meal {i} was finished to the last spoon"));   // past an expansion's default page
        var liked = await Ahe(home).UnderstandAsync("Xiaoman liked the soup", [new(said)], "turn-1", because: meals);
        Assert.Equal(12, liked.Because.Count);
        var polite = (await Ahe(home).ChangeAsync(liked, "Xiaoman was being polite", "the bowl was left half full", "turn-2"))!;
        var back = (await Ahe(home).ChangeAsync(polite, "Xiaoman liked the soup", "Xiaoman asked for the recipe", "turn-3"))!;

        Assert.NotEqual(liked.Entry.Reference, back.Entry.Reference);
        Assert.True(back.Stands);
        Assert.Equal(["the bowl was left half full", "Xiaoman asked for the recipe"], back.Before.Reverse().Select(b => b.GivenUpBecause));
        // told again, each act answers with what it made
        Assert.Equal(back.Entry.Reference, (await Ahe(home).ChangeAsync(polite, "Xiaoman liked the soup", "Xiaoman asked for the recipe", "turn-3"))!.Entry.Reference);
        Assert.Equal(liked.Entry.Reference, (await Ahe(home).UnderstandAsync("Xiaoman liked the soup", [new(said)], "turn-1")).Entry.Reference);
    }

    /// <summary>Why a companion is a task and not a scope: the layout that looks simpler hands one companion another's thought.</summary>
    [Fact]
    public async Task In_one_task_with_a_scope_each_a_recall_brings_one_companion_the_others_thought_and_with_a_task_each_it_does_not()
    {
        using var home = Open();
        var said = (await Engine(home).RememberAsync(new MemoryWrite("shared", "said", Staying))).Reference;
        await Engine(home).RememberAsync(new MemoryWrite("shared", "ahe", "Xiaoman is tired") { Links = [new(said, "rests-on", Symmetric: true)] });
        await Engine(home).RememberAsync(new MemoryWrite("shared", "shitou", "Xiaoman hopes for company") { Links = [new(said, "rests-on", Symmetric: true)] });
        Assert.Contains("Xiaoman hopes for company",
            (await Engine(home).RecallAsync(new MemoryQuery("shared", "ahe", "Xiaoman tired"))).Items.Select(i => i.Headline));

        var words = await Words(home).KeepAsync(Staying, "Xiaoman", "message-12");
        await Ahe(home).UnderstandAsync("Xiaoman is tired", [new(words)], "turn-1");
        await Shitou(home).UnderstandAsync("Xiaoman hopes for company", [new(words)], "turn-1");
        Assert.Equal(["Xiaoman is tired"], await Ask(home, "companion/ahe", "Xiaoman tired"));
    }
}
