using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Lyntai.Inference;

namespace Lyntai.EmbeddedAssistant;

/// <summary>Rules in a model's place, so the sample runs with no network. It answers from the text it is handed and nothing else, and it
/// is naive on purpose: it takes the FIRST thing that fits, so anything out of date in its prompt comes out in its answer.
/// <para>Two of them, because the tool loop speaks to a model in two ways: "stand-in-a" calls tools natively, "stand-in-b" through the
/// loop's prompt protocol, as a model without tool support does.</para></summary>
public static partial class StandInModel
{
    public static LyntaiBuilder AddStandInModels(this LyntaiBuilder builder) => builder
        .AddBridgeProvider("stand-in-a", (request, _) => Task.FromResult(Decide(request) switch
        {
            (null, var answer) => new TextResponse(answer, ProviderVerdict.Ok),
            (var tool, var args) => new TextResponse("", ProviderVerdict.Ok) { ToolCalls = [new TextToolCall(Guid.NewGuid().ToString("N"), tool, args)] },
        }), capabilities: new ProviderCapabilities { SupportsToolCalls = true })
        .AddBridgeProvider("stand-in-b", (request, _) => Task.FromResult(new TextResponse(Decide(request) switch
        {
            (null, var answer) => JsonSerializer.Serialize(new { final = answer }),
            (var tool, var args) => $$"""{"tool":"{{tool}}","arguments":{{args}}}""",
        }, ProviderVerdict.Ok)));

    private sealed record Shown(string Id, string Head, string Text);

    private static (string? Tool, string Text) Decide(TextRequest request) => Decide(
        request.Messages.First(m => m.Role == "user" && m.Content.Contains(" says now [")).Content,
        // both ways the loop hands a result back
        [.. request.Messages.Where(m => m.Role == "tool" || m.Role == "user" && m.Content.StartsWith("Tool \"")).Select(m => m.Content)]);

    /// <summary>The rules: what to do next, from the words handed over and what the tools have answered since.</summary>
    internal static (string? Tool, string Text) Decide(string brief, IReadOnlyList<string> results)
    {
        var split = brief.LastIndexOf(" says now [", StringComparison.Ordinal);
        var now = brief[(brief.IndexOf('\n', split) + 1)..];
        var nowId = Regex.Match(brief[split..], @"\[(\d+)\]").Groups[1].Value;
        var desk = Item().Matches(brief[..split]).Select(m => new Shown(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value.Replace("> ", "").Trim())).ToList();
        var papers = desk.Where(i => i.Head.Contains("brought by")).ToList();
        var said = desk.Except(papers).ToList();

        if (Regex.Match(now, @"[Bb]ook .*?(\d{1,2} March)") is { Success: true } wanted)
            return results.Count == 0 ? ("calendar_book", Json(new { day = Iso(wanted.Groups[1].Value), title = "Choir concert" })) : (null, $"{results[^1]} You asked for it here [{nowId}].");
        if (People().Match(now).Success && now.Contains("not ") && said.Find(i => People().IsMatch(i.Text)) is { } before)
            return results.Count == 0 ? ("desk_taken_back", Json(new { item = before.Id, quote = now, only = People().Match(before.Text).Value })) : (null, $"{results[^1]} [{nowId}]");
        if (now.StartsWith("How many"))
            return (null, said.Find(i => People().IsMatch(i.Text)) is { } count ? $"{count.Head} \"{count.Text}\" [{count.Id}]" : "Nobody has said yet. How many are you expecting?");
        if (now.Contains("deposit"))
            return (null, brief.Split('\n').FirstOrDefault(l => l.Contains("deposit of")) is { } line   // wherever it stands, an old answer included
                ? $"{line} [{papers.Find(p => p.Text.Contains("deposit of"))?.Id ?? "0"}]" : "Nothing on the desk says. Could you bring the hall's rules?");
        if (!now.Contains("evening") && !now.Contains("stand")) return (null, "I stand in for a model and know only the questions in this sample's README.");

        if (results.Count == 0) return ("calendar_list", "{}");
        var letter = papers.Find(p => March().IsMatch(p.Text));
        if (letter is null) return (null, "Nothing on the desk says when the choir can sing. Could you bring their letter?");
        var days = March().Matches(letter.Text).Select(m => m.Value).ToList();
        if (now.Contains("stand"))
        {
            var booked = results[^1].Split('\n').FirstOrDefault(l => l.Contains("Choir"));
            var fits = booked is not null && days.Any(d => booked.Contains(Iso(d)));
            var people = said.Find(i => People().IsMatch(i.Text));
            return (null, $"Calendar: {booked ?? "nothing booked for the choir"}. The letter says \"{letter.Text}\" [{letter.Id}], so it {(fits ? "fits" : "does NOT fit")}."
                + (people is null ? "" : $" {people.Head} \"{people.Text}\" [{people.Id}]"));
        }
        return days.Find(d => !results[^1].Contains(Iso(d))) is { } free
            ? (null, $"{free}: the choir can sing then [{letter.Id}], and the calendar shows it free.") : (null, $"None: every evening the choir offers [{letter.Id}] is taken.");
    }

    private static string Json(object arguments) => JsonSerializer.Serialize(arguments);
    private static string Iso(string day) => DateOnly.ParseExact(day + " 2026", "d MMMM yyyy", CultureInfo.InvariantCulture).ToString("yyyy-MM-dd");

    [GeneratedRegex(@"^\[(\d+)\] (.*)\n((?:> .*\n?)+)", RegexOptions.Multiline)] private static partial Regex Item();
    [GeneratedRegex(@"\d+ people")] private static partial Regex People();
    [GeneratedRegex(@"\d{1,2} March")] private static partial Regex March();
}
