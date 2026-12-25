using System.Globalization;
using Lyntai.Memory;
using Lyntai.Memory.Seeding;
using Lyntai.OpenMatters;
using Microsoft.Extensions.DependencyInjection;

namespace Lyntai.Tests.Memory;

/// <summary>
/// <b>Four ways to open a session, over one authored life</b>: the engine's own recall with no question, the most intense entries,
/// the most intense not marked resolved (Ombre-Brain's reading), and the matters someone stated (<c>docs/DECISIONS.md</c> D415).
/// <para>It shows what each reading CAN tell apart, given a correct statement. The author decided what is open, so a clean page
/// here is availability and never evidence that people are served better.</para>
/// </summary>
public class OpenMattersBaselineTests
{
    private const int Slots = 3;

    /// <param name="Arousal">How strongly it was felt, 0 to 1.</param>
    /// <param name="Open">Whether someone said it is unsettled.</param>
    /// <param name="Settled">What came of it, where it was settled.</param>
    private sealed record Moment(string Text, double Arousal, bool Open, string? Settled = null);

    private static readonly Dictionary<string, Moment[]> Lives = new()
    {
        ["en"] =
        [
            new("the landlord still owes the deposit", 0.85, Open: true),
            new("send Lin the reading list by Friday", 0.10, Open: true),
            new("return the borrowed drill", 0.15, Open: true),
            new("waiting for the scan, terrified", 0.95, Open: true, Settled: "the scan was clear"),
            new("cried through the whole concert, best night in years", 0.95, Open: false),
            new("screamed at the final whistle, we won", 0.90, Open: false),
        ],
        ["zh"] =
        [
            new("房东还没退押金", 0.85, Open: true),
            new("答应周五前把书单发给小林", 0.10, Open: true),
            new("借的电钻要还", 0.15, Open: true),
            new("等复查结果，怕得要命", 0.95, Open: true, Settled: "复查没事"),
            new("演唱会哭了一整晚，太幸福了", 0.95, Open: false),
            new("终场哨响我们赢了，喊到失声", 0.90, Open: false),
        ],
    };

    /// <summary>A channel that leads a recall with what was felt most, D169's expressible form.</summary>
    private sealed class IntensitySeeds(bool skipResolved) : IMemorySeedSource
    {
        public string Name => "intensity";
        public bool Pins => true;

        public async Task<IReadOnlyList<GraphNode>> SeedAsync(MemorySeedRequest request, CancellationToken ct) =>
            [.. (await request.Store.SeedAsync(request.Engine, request.Query.TaskKey, request.Query.Scope, null, int.MaxValue, ct))
                .Where(n => n.Metadata?.ContainsKey("arousal") == true && !(skipResolved && n.Metadata.ContainsKey("resolved")))
                .Select(n => n with { Matched = true, Relevance = double.Parse(n.Metadata!["arousal"], CultureInfo.InvariantCulture) })
                .OrderByDescending(n => n.Relevance).Take(request.Limit)];
    }

    private static async Task<List<string>> OpenSessionAsync(string reading, Moment[] life)
    {
        var services = new ServiceCollection();
        services.AddLyntai(b => b.UseInMemoryStorage().AddMemoryEngine("m", e =>
        {
            if (reading.StartsWith("intense", StringComparison.Ordinal))
                e.UseGraph(seedSources: [new IntensitySeeds(reading == "intense, unresolved")]);
            else e.UseGraph();
        }).AddOpenMatters("m"));
        using var host = services.BuildServiceProvider();
        var engine = host.GetRequiredService<IMemoryEngineFactory>().Get("m");
        var book = host.GetRequiredService<MatterBook>();

        foreach (var moment in life)
        {
            var felt = new Dictionary<string, string> { ["arousal"] = moment.Arousal.ToString(CultureInfo.InvariantCulture) };
            var write = new MemoryWrite("me", "chat", moment.Text, Metadata: felt);
            if (reading != "stated")
            {
                // the best case for the resolved flag: whoever settled the matter remembered to set it
                if (moment.Settled is not null) felt["resolved"] = "1";
                await engine.RememberAsync(write);
                if (moment.Settled is not null) await engine.RememberAsync(new("me", "chat", moment.Settled));
                continue;
            }
            if (!moment.Open) { await engine.RememberAsync(write); continue; }
            var matter = await book.OpenAsync(write);
            if (moment.Settled is not null) Assert.True(await book.SettleAsync(matter, new("me", "chat", moment.Settled)));
        }
        for (var i = 0; i < 20; i++) await engine.RememberAsync(new("me", "chat", $"small talk {i}"));

        return reading == "stated"
            ? [.. (await book.ToRaiseAsync("me", "chat", TimeSpan.Zero, Slots)).Select(m => m.Text)]
            : [.. (await engine.RecallAsync(new MemoryQuery("me", "chat", Limit: Slots))).Items.Select(i => i.Headline)];
    }

    [Theory]
    [InlineData("most recent", 0, 0)]
    [InlineData("intense", 0, 3)]
    [InlineData("intense, unresolved", 1, 2)]
    [InlineData("stated", 3, 0)]
    public async Task What_a_session_opens_with(string reading, int open, int over)
    {
        foreach (var life in Lives.Values)
        {
            var opened = await OpenSessionAsync(reading, life);

            bool Among(string text, bool stillOpen) =>
                life.Any(m => m.Text == text && (m.Open && m.Settled is null) == stillOpen);
            Assert.Equal((open, over), (opened.Count(t => Among(t, true)), opened.Count(t => Among(t, false))));
        }
    }

    [Fact]
    public async Task A_matter_nobody_stated_is_not_brought_back()   // the price of stating rather than inferring
    {
        var unstated = Lives["en"].Select(m => m with { Open = false, Settled = null }).ToArray();

        Assert.Empty(await OpenSessionAsync("stated", unstated));
    }
}
