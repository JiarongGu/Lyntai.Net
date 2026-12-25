using Lyntai;
using Lyntai.Memory;
using Lyntai.OpenMatters;
using Microsoft.Extensions.DependencyInjection;

// Two sessions over one memory kept as readable files, no model and no network. The second starts four days later in a new
// container, and prints what each way of opening it brings back.
Console.OutputEncoding = System.Text.Encoding.UTF8;
if (args is ["wander"]) { await WanderDemo.RunAsync(); return; }   // the other recipe here: WANDER.md
var folder = args.Length > 0 ? args[0] : Path.Combine(AppContext.BaseDirectory, $"demo-{Guid.NewGuid():N}");
var today = new DateTimeOffset(2026, 3, 2, 9, 0, 0, TimeSpan.Zero);

ServiceProvider Session()
{
    var services = new ServiceCollection();
    services.AddLyntai(cfg => cfg.UseFileSystemStorage(o => o.Root = folder)
        .AddMemoryEngine("companion", e => e.UseGraph())
        .AddOpenMatters("companion", () => today));
    return services.BuildServiceProvider();
}
MemoryWrite Say(string text) => new("me", "chat", text);

using (var first = Session())
{
    var engine = first.GetRequiredService<IMemoryEngineFactory>().Get("companion");
    var book = first.GetRequiredService<MatterBook>();

    await engine.RememberAsync(Say("演唱会哭了一整晚，太幸福了"));                                   // strong, and over: only an event
    var quarrel = await engine.RememberAsync(Say("和房东在电话里吵了一架"));
    await book.OpenAsync(Say("房东还没退押金") with { Links = [new(quarrel.Reference, "left-open-by", Symmetric: true)] });
    await book.OpenAsync(Say("答应把书单发给小林"));                                               // said flatly, and still open
    await book.OpenAsync(Say("周五的面试结果怎么样"), from: today.AddDays(4));
    var scan = await book.OpenAsync(Say("复查结果还没出来"));
    await book.SettleAsync(scan, Say("复查没事，医生说放心"));
    for (var i = 1; i <= 12; i++) await engine.RememberAsync(Say($"闲聊 {i}"));
}

today = today.AddDays(4);
using (var second = Session())
{
    var engine = second.GetRequiredService<IMemoryEngineFactory>().Get("companion");
    var book = second.GetRequiredService<MatterBook>();

    Console.WriteLine("A recall with no question, as the engine reads it today:");
    foreach (var item in (await engine.RecallAsync(new MemoryQuery("me", "chat", Limit: 3))).Items) Console.WriteLine($"- {item.Headline}");

    var matters = await book.ToRaiseAsync("me", "chat", quiet: TimeSpan.FromDays(3), limit: 3);
    Console.WriteLine($"\nWhat the host puts in the session's first prompt:\n{MatterBook.Render(matters)}");
    foreach (var matter in matters) await book.RaisedAsync("me", matter);
    Console.WriteLine($"\nRaised once, so a session an hour later is told {(await book.ToRaiseAsync("me", "chat", TimeSpan.FromDays(3), 3)).Count} of them.");

    Console.WriteLine("\nAsked about the check-up:");
    foreach (var item in (await engine.RecallAsync(new MemoryQuery("me", "chat", "复查", 3))).Items) Console.WriteLine($"- {item.Headline}");
}
if (args.Length == 0) Directory.Delete(folder, recursive: true);
