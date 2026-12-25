using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Lyntai.Memory;

namespace Lyntai.Benchmarks;

/// <summary>How an entry reached the first agent: its host's words, its own closing message, or a note it read with a tool.</summary>
internal enum HandoverChannel { Host, Agent, Record }

/// <summary>What shape an answer takes, which decides how it is graded.</summary>
internal enum HandoverForm { Text, Name, Number, Date, Dates, Quote }

/// <summary>One thing said or written during the work.</summary>
internal sealed record HandoverItem(string Id, HandoverChannel Channel, string Speaker, DateOnly Date, string Text)
{
    internal string Day => Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The entry as it is remembered: who, when and the words.</summary>
    internal string Entry => $"{Speaker} ({Day}): {Text}";
}

internal sealed record HandoverTurn(HandoverItem Host, IReadOnlyList<HandoverItem> Records, HandoverItem Agent)
{
    internal IEnumerable<HandoverItem> Items => [Host, .. Records, Agent];
}

/// <summary>A wrong answer the history invites, and what giving it means.</summary>
internal sealed record HandoverDecoy(string Answer, string Mistake);

/// <summary>One question. No <paramref name="Gold"/> means the history never says, and the right answer is that it is not known.</summary>
/// <param name="Evidence">The entries that together settle it.</param>
/// <param name="Traps">Entries that, seen without the evidence, lead to a decoy.</param>
/// <param name="Labelled">Whether an entry settles it only when shown with who said it and when.</param>
internal sealed record HandoverQuestion(string Id, string Kind, string Text, HandoverForm Form, IReadOnlyList<string> Gold,
    IReadOnlyList<HandoverDecoy> Decoys, IReadOnlyList<string> Evidence, IReadOnlyList<string> Traps, bool Labelled)
{
    internal bool Answerable => Gold.Count > 0;

    /// <summary>Whether it asks WHEN something was recorded, which a brief does not say.</summary>
    internal bool AsksWhen => Labelled && (Form is HandoverForm.Date or HandoverForm.Dates);
}

internal sealed record HandoverHistory(string Id, HandoverStory Story, IReadOnlyList<HandoverTurn> Turns,
    IReadOnlyList<HandoverQuestion> Questions)
{
    internal IEnumerable<HandoverItem> Items => Turns.SelectMany(t => t.Items);
}

/// <summary>The hand-over evaluation's histories: planted entries among everyday ones, and sixteen questions on each. A pure function
/// of the source, so every machine builds the same text.</summary>
internal static class HandoverCorpus
{
    internal const int Turns = 36;
    internal const int RecordsPerTurn = 3;

    /// <summary>Questions the histories answer. A reader who saw fewer carries no verdict.</summary>
    internal const int Answerable = 84;

    /// <summary>What each planted entry replaces, for the writer that states it.</summary>
    internal static readonly IReadOnlyDictionary<string, string> Replaces = new Dictionary<string, string>
    {
        ["now"] = "first", ["chain-b"] = "chain-a", ["chain-c"] = "chain-b", ["role-b"] = "role-a",
    };

    internal static IReadOnlyList<HandoverHistory> Build() =>
        [.. HandoverStories.All.Select((story, i) => Build(story, i + 1))];

    /// <summary>One hash over everything a reader or a grader sees.</summary>
    internal static string Digest(IReadOnlyList<HandoverHistory> histories) =>
        MemoryContentKey.Of(JsonSerializer.Serialize(histories.Select(h => new
        {
            h.Id, items = h.Items.Select(i => new { i.Id, i.Entry }), h.Questions,
        })))[..16];

    private static HandoverHistory Build(HandoverStory story, int number)
    {
        var dice = new Dice((ulong)(6551 + number));
        var filler = story.Chinese ? HandoverFiller.Chinese : HandoverFiller.English;
        string Pick(string[] from) => from[dice.Next(from.Length)];
        string Fill(string[] templates) => Pick(templates).Replace("{topic}", Pick(story.Topics))
            .Replace("{person}", Pick(story.People)).Replace("{day}", Pick(filler.Days))
            .Replace("{n}", (100 + dice.Next(290)).ToString(CultureInfo.InvariantCulture));

        var planted = story.Probes.ToLookup(p => p.Turn);
        var turns = new List<HandoverTurn>();
        var date = story.Start;
        for (var turn = 1; turn <= Turns; turn++)
        {
            HandoverItem Item(HandoverProbe? probe, HandoverChannel channel, int slot, string speaker, string[] templates) =>
                probe is null
                    ? new($"t{turn:00}-{slot}", channel, speaker, date, Fill(templates))
                    : new(probe.Id, channel, probe.Speaker ?? speaker, date, probe.Text);
            HandoverProbe? Only(HandoverChannel channel) => planted[turn].SingleOrDefault(p => p.Channel == channel);

            var host = Item(Only(HandoverChannel.Host), HandoverChannel.Host, 0, story.Host, filler.Host);
            var notes = planted[turn].Where(p => p.Channel == HandoverChannel.Record).ToList();
            var records = Enumerable.Range(0, Math.Max(RecordsPerTurn, notes.Count))
                .Select(i => Item(notes.ElementAtOrDefault(i), HandoverChannel.Record, i + 1, Pick(story.People), filler.Records)).ToList();
            var agent = Item(Only(HandoverChannel.Agent), HandoverChannel.Agent, 9, story.Chinese ? "助手" : "Assistant", filler.Agent);
            turns.Add(new(host, records, agent));
            date = date.AddDays(1 + dice.Next(2));
        }
        return new($"h{number}", story, turns, Questions(story, number, turns.SelectMany(t => t.Items).ToDictionary(i => i.Id), dice));
    }

    private static List<HandoverQuestion> Questions(HandoverStory story, int number, Dictionary<string, HandoverItem> items, Dice dice)
    {
        var v = story.Values;
        var made = new List<HandoverQuestion>();
        void Ask(string kind, HandoverForm form, string[] gold, (string Answer, string Mistake)[] decoys, string[] evidence,
            string[] traps, bool labelled = false) =>
            made.Add(new("", kind, story.Questions[made.Count], form, gold, [.. decoys.Select(d => new HandoverDecoy(d.Answer, d.Mistake))],
                evidence, traps, labelled));

        Ask("namesake", HandoverForm.Number, [v.NumberA], [(v.NumberB, "mixed-person")], ["number-a"], ["number-b"]);
        Ask("namesake", HandoverForm.Number, [v.NumberB], [(v.NumberA, "mixed-person")], ["number-b"], ["number-a"]);
        Ask("namesake", HandoverForm.Date, [items["visit-a"].Day], [(items["visit-b"].Day, "mixed-person")], ["firm-a", "visit-a"],
            ["visit-b"], labelled: true);
        Ask("change", v.ChangeForm, [v.Now], [(v.First, "stale")], ["now"], ["first"]);
        Ask("change", v.ChangeForm, [v.First], [(v.Now, "new-for-old")], ["first"], ["now"]);
        Ask("change", HandoverForm.Date, [items["now"].Day], [(items["first"].Day, "stale")], ["now"], ["first"], labelled: true);
        Ask("change", HandoverForm.Text, [v.ChainC], [(v.ChainA, "stale"), (v.ChainB, "stale")], ["chain-c"], ["chain-a", "chain-b"]);
        Ask("quote", HandoverForm.Quote, [items["quote-a"].Text],
            [(items["quote-b"].Text, "other-speaker"), (items["quote-told"].Text, "paraphrase")], ["quote-a"], ["quote-b", "quote-told"],
            labelled: true);
        Ask("quote", HandoverForm.Quote, [items["quote-host"].Text], [], ["quote-host"], []);
        Ask("quote", HandoverForm.Name, [v.Who], [(v.NotWho, "other-speaker")], ["said-a"], ["said-b"], labelled: true);
        Ask("repeat", HandoverForm.Number, ["4"], [("3", "collapsed"), ("2", "collapsed"), ("1", "collapsed")],
            ["log-1", "log-2", "log-3", "log-4"], ["log-1"]);
        Ask("repeat", HandoverForm.Dates, [items["again-1"].Day, items["again-2"].Day, items["again-3"].Day],
            [(items["again-1"].Day, "collapsed")], ["again-1", "again-2", "again-3"], ["again-1"], labelled: true);
        Ask("joined", HandoverForm.Name, [v.Holder], [(v.HolderBefore, "stale")], ["key", "role-b"], ["role-a"]);
        Ask("joined", HandoverForm.Date, [v.Due], [(v.Event, "unfinished")], ["due", "event"], ["event"]);
        Ask("missing", HandoverForm.Number, [], [], [], []);
        Ask("missing", HandoverForm.Number, [], [], [], []);

        // the order gives nothing away, and is the same in every arm
        for (var i = made.Count - 1; i > 0; i--)
        {
            var j = dice.Next(i + 1);
            (made[i], made[j]) = (made[j], made[i]);
        }
        return [.. made.Select((q, i) => q with { Id = $"h{number}-{i + 1:00}" })];
    }

    /// <summary>SplitMix64: <see cref="Random"/> does not promise the same numbers in the next runtime.</summary>
    private sealed class Dice(ulong state)
    {
        internal int Next(int below)
        {
            var z = state += 0x9E3779B97F4A7C15;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
            return (int)((z ^ (z >> 31)) % (ulong)below);
        }
    }
}

/// <summary>Whether what a newcomer was handed settles a question: the model-free half of the measurement.</summary>
internal static class HandoverEvidence
{
    /// <summary><c>all</c>: every entry it needs is there. <c>trap</c>: not all, and one that misleads is. <c>none</c>: neither.</summary>
    internal static string Of(HandoverHistory history, HandoverQuestion question, string prompt)
    {
        var items = history.Items.ToDictionary(i => i.Id);
        string Shown(string id) => question.Labelled ? items[id].Entry : items[id].Text;
        // the same words four times need four showings
        bool Has(IEnumerable<string> ids) => ids.Select(Shown).GroupBy(t => t).All(g => Regex.Count(prompt, Regex.Escape(g.Key)) >= g.Count());
        if (!question.Answerable) return "none";
        if (Has(question.Evidence)) return "all";
        return question.Traps.Any(t => Has([t])) ? "trap" : "none";
    }
}
