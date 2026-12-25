using Lyntai;
using Lyntai.Companions;
using Lyntai.Memory;
using Microsoft.Extensions.DependencyInjection;

// One table, three days, over one SQLite file: no model, no network, and everyone at it is made up. Each day opens the file anew, and the
// application tells its events again from the first one, as an application that keeps an event log does.
//   dotnet run                   all three days, on a file that is deleted afterwards
//   dotnet run -- home.db 1      one day at a time, each in a process of its own; then 2, then 3
Console.OutputEncoding = System.Text.Encoding.UTF8;
var file = args.Length > 0 ? Path.GetFullPath(args[0]) : Path.Combine(AppContext.BaseDirectory, $"demo-{Guid.NewGuid():N}.db");
var days = args.Length > 1 ? args[1..] : ["1", "2", "3"];
const string Balcony = "project/balcony";

foreach (var day in days.Select(int.Parse))
{
    var services = new ServiceCollection();
    services.AddLyntai(cfg => cfg.UseSqliteStorage(file).AddMemoryEngine("home", e => e.UseGraph()).AddSharedWords("home"));
    await using var home = services.BuildServiceProvider();   // disposing it closes the file
    var engine = home.GetRequiredService<IMemoryEngineFactory>().Get("home");
    var words = home.GetRequiredService<SharedWords>();
    var (ahe, shitou) = (words.CompanionOf("companion/ahe"), words.CompanionOf("companion/shitou"));

    // the days before are told again first; what they already wrote is found and left as it is
    for (var past = 1; past < day; past++) await HappenedAsync(past);

    switch (day)
    {
        case 1:
            await HappenedAsync(1);
            Console.WriteLine("第一天：小满说了句“到这里吧”。阿禾想起石头的提醒，把两句话放在一起重新想过。");
            Show("阿禾", (await ahe.FindAsync("table-7/15"))!);
            Show("石头", (await shitou.FindAsync("table-7/16"))!);
            break;

        case 2:
            await HappenedAsync(2);
            Console.WriteLine("\n第二天：小满把那句话说全了。值得复看的体会：");
            foreach (var (name, who) in new[] { ("阿禾", ahe), ("石头", shitou) })
                foreach (var held in await who.ToReconsiderAsync()) Show(name, held);
            break;

        case 3:
            Console.WriteLine("\n第三天，新会话。聊到“到这里吧”，阿禾想起的是：");
            foreach (var held in await ahe.RecallAsync("到这里吧")) Show("阿禾", held);
            await HappenedAsync(3);
            Console.WriteLine("\n想过以后，阿禾改了，石头没改：");
            Show("阿禾", (await ahe.FindAsync("table-9/3"))!);
            Show("石头", (await shitou.FindAsync("table-9/3"))!);

            await HappenedAsync(1); await HappenedAsync(2); await HappenedAsync(3);
            Console.WriteLine($"\n全部重放一遍之后，关于这句话的体会：阿禾 {(await ahe.RecallAsync("到这里吧")).Count} 条（小满和老周各说过一次），石头 "
                + $"{(await shitou.RecallAsync("到这里吧")).Count} 条；还要复看 {(await ahe.ToReconsiderAsync()).Count + (await shitou.ToReconsiderAsync()).Count} 条");
            Console.WriteLine($"阳台项目：{(await engine.RecallAsync(new MemoryQuery(Balcony, Query: "花盆"))).Items.Single().Headline}");
            break;
    }

    // the application's event log: each event under the id it already had
    async Task HappenedAsync(int on)
    {
        var said = await words.KeepAsync("到这里吧", by: "小满", source: "table-7/12");
        var reminder = await words.KeepAsync("小满累的时候话就短，不是赶人", by: "石头", source: "table-7/14");   // said aloud, so it is shared
        switch (on)
        {
            case 1:
                var door = await ahe.RememberAsync("上次小满说完这句就关了门", source: "table-3/8");
                var alone = await ahe.UnderstandAsync("小满想一个人待着", [new(said, "听成了送客")], source: "table-7/13", why: "上次就是这样", because: [door]);
                await ahe.ChangeAsync(alone, "小满是累了，不是赶我走", why: "石头见过的次数比我多，我只见过一次", source: "table-7/15",
                    of: [new(said, "今天确实到这里"), new(reminder, "短话不等于生气")]);
                await shitou.UnderstandAsync("小满今天撑不住了", [new(said, "声音比平时轻")], source: "table-7/16", why: "话短，声音也轻");

                // the same words from someone else, on another day
                var walk = await words.KeepAsync("到这里吧", by: "老周", source: "walk-3/4");
                await ahe.UnderstandAsync("老周膝盖不行了，下次选平路", [new(walk, "他说的是路")], source: "walk-3/5");
                await engine.RememberAsync(new MemoryWrite(Balcony, "log", "东边那排花盆下午两点以后才有太阳，番茄放那边"));
                break;

            case 2:
                await words.CorrectAsync(said, "到这里吧，是说这一章写到这里，人别走", why: "话说短了", by: "小满", source: "table-9/2");
                break;

            case 3:
                var full = (await words.SinceAsync(said.Entry.Reference))[^1];
                await ahe.ChangeAsync((await ahe.FindAsync("table-7/15"))!, "小满想有人陪着，只是不想再写了", why: "他说了人别走", source: "table-9/3",
                    of: [new(full, "这回说全了"), new(reminder, "仍然成立，只是少说了一半")]);
                var hand = await shitou.RememberAsync("那天小满是扶着桌子站起来的", source: "table-7/16");
                await shitou.KeepAsync((await shitou.FindAsync("table-7/16"))!, why: "累是真的，订正没有改这一点", source: "table-9/3", because: [hand]);
                break;
        }
    }
}
if (args.Length == 0) File.Delete(file);

static void Show(string name, Understanding held, string indent = "")
{
    Console.WriteLine($"{indent}- {name}：{held.Text}{(held.Why is { } why ? $"  （{why}）" : "")}");
    foreach (var from in held.Influences)
    {
        Console.WriteLine($"{indent}    {from.Heard?.By}当时说（{from.Heard?.Source}）：“{from.Heard?.Text}”{(from.Effect is { } effect ? $"  我听到的：{effect}" : "")}");
        if (from.Words.Count > 1) Console.WriteLine($"{indent}      现在是（{from.Now?.Source}）：“{from.Now?.Text}”  因为{from.Heard?.EndedBecause}{(from.Changed && held.Stands ? "  <- 还没想过" : "")}");
    }
    foreach (var lived in held.Because) Console.WriteLine($"{indent}    经历：{lived.Content}");
    foreach (var kept in held.Kept) Console.WriteLine($"{indent}    看过仍保留：{kept.Why}{string.Concat(kept.Because.Select(b => $"；{b.Content}"))}");
    if (indent.Length == 0) foreach (var before in held.Before) Show($"{name}以前想的", before, "      ");
}
