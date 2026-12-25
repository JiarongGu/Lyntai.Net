using Lyntai.Memory;
using Microsoft.Extensions.DependencyInjection;

namespace Lyntai.OpenMatters;

/// <summary>A stage night, from dreading it to handing back the costume, told between other things and asked about months later in a
/// new container. No model and no network: <c>dotnet run --project samples/Lyntai.OpenMatters -- wander</c>.</summary>
internal static class WanderDemo
{
    public static async Task RunAsync()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, $"wander-{Guid.NewGuid():N}");
        ServiceProvider Session()
        {
            var services = new ServiceCollection();
            services.AddLyntai(cfg => cfg.UseFileSystemStorage(o => o.Root = folder)
                .AddMemoryEngine("companion", e => e.UseGraph(lenses: FeelingWander.Lenses))
                .AddFeelingWander("companion"));
            return services.BuildServiceProvider();
        }
        static MemoryWrite Say(string text) => new("me", "chat", text);
        static DateTimeOffset On(int year, int month, int day, int hour) => new(year, month, day, hour, 0, 0, TimeSpan.FromHours(8));

        using (var first = Session())
        {
            var engine = first.GetRequiredService<IMemoryEngineFactory>().Get("companion");
            var feelings = first.GetRequiredService<FeelingWander>();

            var happy = On(2026, 2, 20, 14);   // one sentence twice within a minute, about two things
            await feelings.KeepAsync(Say("我好高兴。"), "画画", happy, "chat/m5");
            await feelings.KeepAsync(Say("我好高兴。"), "旅行", happy.AddSeconds(22), "chat/m6");
            var school = await feelings.KeepAsync(Say("小学汇报的时候我卡住了，台下都笑了"), "小学汇报", On(2019, 6, 1, 20), "diary/2019-06-01");
            await feelings.KeepAsync(Say("下周末演出，我怕到时候忘词") with { Links = [new(school.Reference, "reminds-of", Symmetric: true)] },
                "话剧", On(2026, 3, 2, 22), "chat/8841", felt: "声音有点抖");
            await engine.RememberAsync(Say("中午吃了牛肉面"));
            await feelings.KeepAsync(Say("面试怕说错话"), "面试", On(2026, 3, 5, 9), "chat/8850");
            await feelings.KeepAsync(Say("今天彩排一句都没卡"), "话剧", On(2026, 3, 7, 21), "chat/8902");
            await feelings.KeepAsync(Say("有点期待周末了"), "话剧", On(2026, 3, 8, 23), "chat/8917");
            await engine.RememberAsync(Say("下雨没带伞"));
            await feelings.KeepAsync(Say("演完了，灯亮起来的时候很安静"), "话剧", On(2026, 3, 14, 22), "chat/9005");
            await feelings.KeepAsync(Say("戏服洗好还给剧团了"), "话剧", On(2026, 3, 20, 18), "chat/9040");
            for (var i = 1; i <= 30; i++) await engine.RememberAsync(Say($"闲聊 {i}"));
        }

        using (var later = Session())
        {
            var engine = later.GetRequiredService<IMemoryEngineFactory>().Get("companion");
            var feelings = later.GetRequiredService<FeelingWander>();

            Console.WriteLine("说起「戏服」，内置的 wander 走到：");
            await foreach (var step in engine.WalkAsync(new MemoryQuery("me", "chat", "戏服") { Lens = MemoryLenses.Wander }))
                foreach (var item in step.NewItems) Console.WriteLine($"- {item.Headline}");

            Console.WriteLine("\n沿着这件事走到，可以直接放进提示词：");
            Console.WriteLine(FeelingWander.Render(await feelings.AboutAsync(new MemoryQuery("me", "chat", "戏服", Limit: 3), maxItems: 12)));

            Console.WriteLine("\n只说「没带伞」，没提演出。内置的 wander 从写在旁边的事碰到其中一幕：");
            WanderMoment? met = null;
            await foreach (var step in engine.WalkAsync(new MemoryQuery("me", "chat", "没带伞") { Lens = MemoryLenses.Wander }))
                met ??= step.NewItems.Select(feelings.Read).FirstOrDefault(m => m.Thread is not null);
            if (met is not null)
            {
                Console.WriteLine($"- {met.Words}\n\n从这一幕的编号展开，不用再搜：");
                Console.WriteLine(FeelingWander.Render(await feelings.FromAsync(met.Item.Reference, "me", maxItems: 12)));
            }

            Console.WriteLine("\n普通查证「忘词」，原话、时间、出处都在：");
            foreach (var item in (await engine.RecallAsync(new MemoryQuery("me", "chat", "忘词", Detail: MemoryDetail.Full) { Lens = MemoryLenses.Lookup })).Items)
                if (feelings.Read(item) is { At: { } at } moment) Console.WriteLine($"- {at:yyyy-MM-dd HH:mm zzz} {moment.Source}: {moment.Words}");

            Console.WriteLine("\n同一句「高兴」隔 22 秒说了两次，正文都只有原话，时间、话题、出处记在旁边：");
            foreach (var item in (await engine.RecallAsync(new MemoryQuery("me", "chat", "高兴", Detail: MemoryDetail.Full) { Lens = MemoryLenses.Lookup })).Items)
                if (feelings.Read(item) is { At: { } at } moment) Console.WriteLine($"- [{item.Content}] {at:HH:mm:ss} {moment.Thread} {moment.Source}");
        }
        Directory.Delete(folder, recursive: true);
    }
}
