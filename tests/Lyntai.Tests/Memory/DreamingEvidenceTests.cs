using System.Text.Json;
using Lyntai.Dreaming;
using Lyntai.Inference;
using Lyntai.Memory;
using Lyntai.Storage;
using Lyntai.Tests.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Lyntai.Tests.Memory;

/// <summary>What the sources say, what one of them asked for once, and what the dream itself suggests stay apart
/// from the proposal to the text an agent reads.</summary>
public sealed class DreamingEvidenceTests : IDisposable
{
    private const string Held = "港口那边说有人建议用二维码验票，等我确认再改，先别把这个方案发出去。";
    private const string Final = "One last change for the harbour club. Open at 19:10. Keep the cobalt list on paper. No QR codes.";
    private const string Cable = "The hall manager says the spare cable reaches the screening on Friday.";
    private const string Chart = "A screening in the chart room is set for Friday.";
    private const string Pier = "A screening on the pier is set for Friday.";

    private readonly TempDb _db = new();
    private readonly DreamProvider _provider = new("reader");
    private readonly ServiceProvider _host;
    private DreamJournal Journal => _host.GetRequiredService<DreamJournal>();

    public DreamingEvidenceTests()
    {
        var services = new ServiceCollection();
        services.AddLyntai(b =>
        {
            b.Services.AddSingleton<IModelProvider>(_provider);
            b.UseSqliteStorage(_db.Factory).AddDreaming(new(Grade: _ => MemoryGrade.Associative))
                .AddTextClient("dream", c => c.UseCandidates(new ProviderCandidate("reader", "large")));
        });
        _host = services.BuildServiceProvider();
    }

    public void Dispose() { _host.Dispose(); _db.Dispose(); }

    private async Task<long> Book(params string[] texts)
    {
        var notes = _host.GetRequiredService<ICuratedMemoryStore>();
        foreach (var text in texts) await notes.AddAsync("note", text, taskKey: "t", scope: "s");
        return await Journal.CreateAsync(new("t", "s"));
    }

    private static object Change(string kind, string text, string? use = null, bool promote = false, params int[] sources)
    {
        var change = new Dictionary<string, object>
        {
            ["kind"] = kind, ["text"] = text, ["evidence"] = sources.Select(source => new { source }),
        };
        if (use != null) change["use"] = use;
        if (promote) change["promote"] = true;
        return change;
    }

    private void Propose(params object[] changes) =>
        _provider.Replies.Enqueue(new(JsonSerializer.Serialize(new { changes }), ProviderVerdict.Ok));

    private void Judge(params object[] checks) =>
        _provider.Checker.Replies.Enqueue(new(JsonSerializer.Serialize(new { checks }), ProviderVerdict.Ok));

    private static object Verdict(int id, int[][] support, bool misattributed = false) =>
        new { id, support, contradicts = false, misattributed, kept = Array.Empty<int>() };

    private static string InstructionsOf(TextRequest call) => call.Messages.First(m => m.Role == "system").Content!;

    [Theory]
    [InlineData(DreamCheck.Soft)]
    [InlineData(DreamCheck.Hard)]
    public async Task A_request_for_one_occasion_is_refused_as_a_rule_and_kept_as_the_topic_that_names_it(DreamCheck level)
    {
        var book = await Book(Held, Final);
        const string Topic = "For the harbour club, QR ticket checks were suggested and held for confirmation. The last change was no QR codes.";
        Propose(Change("rule", "Hold any event change until it is confirmed.", promote: true, sources: [1, 2]),
            Change("topic", Topic, sources: [1, 2]));
        Judge(Verdict(1, [[1, 2]], misattributed: true), Verdict(2, [[1], [2]]));
        var plan = await Journal.DreamAsync(book, new("dream") { Check = level });

        Assert.Equal(Topic, Assert.Single(plan.After.Changes).Text);
        Assert.Contains("no wider than its sources", InstructionsOf(Assert.Single(_provider.Calls)));
        var check = Assert.Single(_provider.Checker.Calls);
        Assert.Contains("asked, approved or decided for one", InstructionsOf(check));
        Assert.Contains("\"misattributed\"", check.JsonSchema);
        Assert.Contains(Held, check.Messages.Last().Content);
        Assert.True(await Journal.ApplyAsync(plan));
        Assert.Empty((await Journal.ReadAsync(book)).Context);
    }

    [Fact]
    public async Task An_agent_reads_a_links_use_as_the_dreams_suggestion_beside_untouched_sources()
    {
        var book = await Book(Cable, Pier);
        Propose(Change("link", "Both concern Friday.", "Ask which screening the cable is for.", sources: [1, 2]));
        Assert.True(await Journal.ApplyAsync(await Journal.DreamAsync(book, new("dream"))));

        var snapshot = await Journal.ReadAsync(book);
        var graph = await snapshot.BuildAsync();
        var page = await graph.RecallAsync(new("t", "s", "cable", Detail: MemoryDetail.Full) { Lens = MemoryLenses.Lookup });
        var hit = Assert.Single(page.Items);
        Assert.Equal(Cable, hit.Content);
        Assert.Equal("Both concern Friday. Suggested by the dream: Ask which screening the cable is for.",
            Assert.Single(graph.AssociationsOf(hit.Reference)).Text);
        Assert.Contains("your suggestion, never a fact", InstructionsOf(Assert.Single(_provider.Calls)));
    }

    [Fact]
    public async Task The_check_already_being_made_refuses_a_use_that_joins_two_events_and_keeps_an_unproven_hunch()
    {
        var book = await Book(Cable, Chart, Pier);
        Propose(Change("link", "The cable is for Friday.", "Send the cable to the chart room.", sources: [1, 2]),
            Change("link", "The cable may be for this one.", "Ask which screening the cable is for.", sources: [1, 3]),
            Change("topic", "Two screenings are set for Friday.", sources: [2, 3]));
        // Claims come first, then links in the order offered.
        Judge(Verdict(1, [[1, 2]]), Verdict(2, [[]], misattributed: true), Verdict(3, [[]]));
        var plan = await Journal.DreamAsync(book, new("dream"));

        Assert.Equal(2, plan.After.Calls.Length);
        Assert.Equal(1, plan.After.Calls[0].Rejected);
        Assert.Equal(["The cable may be for this one. Suggested by the dream: Ask which screening the cable is for.",
            "Two screenings are set for Friday."], plan.After.Changes.Select(c => c.Text));
        Assert.All(plan.After.Changes, c => Assert.Null(c.IntuitionAt));
        using var rows = JsonDocument.Parse(Assert.Single(_provider.Checker.Calls).Messages.Last().Content!);
        var link = rows.RootElement[1];
        Assert.True(link.GetProperty("link").GetBoolean());
        Assert.Equal([Cable, Chart], link.GetProperty("sources").EnumerateArray().Select(s => s.GetString()));
        Assert.False(rows.RootElement[0].TryGetProperty("link", out _));
    }

    [Theory]
    [InlineData("alone")]
    [InlineData("failed")]
    [InlineData("silent")]
    public async Task A_link_no_check_answered_for_stays_offered_and_never_costs_a_call(string check)
    {
        var book = await Book(Cable, Pier);
        var link = Change("link", "Both concern Friday.", "Ask which screening the cable is for.", sources: [1, 2]);
        var topic = Change("topic", "A cable and a screening on Friday.", sources: [1, 2]);
        if (check == "alone") Propose(link);
        else Propose(link, topic);
        if (check == "failed") _provider.Checker.Replies.Enqueue(new("", ProviderVerdict.Refused));
        if (check == "silent") Judge(Verdict(1, [[1, 2]]));
        var plan = await Journal.DreamAsync(book, new("dream"));

        Assert.Equal(check == "alone" ? 0 : 1, _provider.Checker.Calls.Count);
        Assert.Equal(check == "silent" ? ["link", "topic"] : ["link"], plan.After.Changes.Select(c => c.Kind));
    }

    [Fact]
    public async Task A_link_that_does_not_fit_the_check_goes_unchecked_instead_of_adding_a_call()
    {
        var book = await Book(Cable + new string('x', 2000), Pier + new string('y', 2000));
        Propose(Change("link", "Both concern Friday.", "Ask which screening the cable is for.", sources: [1, 2]),
            Change("topic", "A cable and a screening on Friday.", sources: [1, 2]));
        var plan = await Journal.DreamAsync(book, new("dream", MaxPromptBytes: 8500));

        var check = Assert.Single(_provider.Checker.Calls);
        using var rows = JsonDocument.Parse(check.Messages.Last().Content!);
        Assert.Equal(1, rows.RootElement.GetArrayLength());
        Assert.Equal(["link", "topic"], plan.After.Changes.Select(c => c.Kind));
        Assert.Equal(2, plan.After.Calls.Length);
    }
}
