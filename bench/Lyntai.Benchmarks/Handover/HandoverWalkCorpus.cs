using System.Globalization;
using System.Text.Json;
using Lyntai.Memory;

namespace Lyntai.Benchmarks;

/// <summary>One thing written down during the work. <paramref name="Where"/> is the log, letters or chat it was written in, which a host
/// knows without a model.</summary>
internal sealed record HandoverNote(string Id, string Matter, DateOnly Date, string Who, string Where, string Words)
{
    internal string Day => Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The entry as it is remembered: who, when and the words.</summary>
    internal string Entry => $"{Who} ({Day}): {Words}";

    /// <summary>The record it belongs to, which is what the memory threads entries by.</summary>
    internal string Record => $"{Matter}/{Where}";
}

/// <summary>One question, asked on a walk of its own.</summary>
/// <param name="Shown">The sets of entries that show the answer; any one set will do, and all of it is needed.</param>
internal sealed record HandoverWalkQuestion(string Matter, bool Chinese, HandoverQuestion Ask, IReadOnlyList<IReadOnlyList<string>> Shown);

/// <summary>The directed walk's material: every matter's entries in one memory, in the order they were written, and the questions.</summary>
internal sealed record HandoverWalkCorpus(IReadOnlyList<HandoverNote> Notes, IReadOnlyList<HandoverWalkQuestion> Questions)
{
    internal IReadOnlyDictionary<string, HandoverNote> ById { get; } = Notes.ToDictionary(n => n.Id);

    internal int Answerable => Questions.Count(q => q.Ask.Answerable);

    /// <summary>One hash over everything a reader or a grader sees.</summary>
    internal string Digest => MemoryContentKey.Of(JsonSerializer.Serialize(new { Notes, Questions }))[..16];

    internal static HandoverWalkCorpus Build()
    {
        var matters = HandoverWalkStories.All.Select(m => (Matter: m, Notes: Read(m))).ToList();
        return new([.. matters.SelectMany(m => m.Notes).OrderBy(n => n.Date)],   // stable: one day keeps the order it was written in
            [.. matters.SelectMany(m => m.Matter.Asks.Select((ask, i) => Question(m.Matter, ask, i + 1, m.Notes.ToDictionary(n => n.Id))))]);
    }

    private static List<HandoverNote> Read(HandoverMatter matter) =>
        [.. matter.Notes.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(line => line.Split(" | ") switch
        {
            [var id, var day, var who, var where, var words] =>
                new HandoverNote(id, matter.Id, DateOnly.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture), who, where, words),
            _ => throw new InvalidDataException($"Not an entry: {line}"),
        })];

    private static HandoverWalkQuestion Question(HandoverMatter matter, HandoverAsk ask, int number, Dictionary<string, HandoverNote> notes)
    {
        static string[] Ids(string of) => [.. of.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(i => i.TrimStart('+'))];
        static string[] Answering(string of) => [.. of.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(i => i[0] != '+')];
        // what the entries say, never a second copy of it typed beside them
        string[] Take(string[] ids) => ask.Take switch
        {
            HandoverTake.Count => [ids.Length.ToString(CultureInfo.InvariantCulture)],
            HandoverTake.Days => [.. ids.Select(i => notes[i].Day).Distinct()],
            HandoverTake.Words => [notes[ids.Single()].Words],
            HandoverTake.Speaker => [notes[ids.Single()].Who],
            _ => [ask.Gold],
        };
        var written = ask.Shown.Split('|', StringSplitOptions.RemoveEmptyEntries);
        var sets = written.Select(Ids).ToList();
        var typed = ask.Take is HandoverTake.Said or HandoverTake.Count;
        return new(matter.Id, matter.Chinese, new($"{matter.Id}-{number:00}", ask.Kind, ask.Text, ask.Form,
            sets.Count == 0 ? [] : Take(Answering(written[0])),
            [.. ask.Decoys.Select(d => new HandoverDecoy(typed ? d.Of : string.Join(", ", Take(Ids(d.Of))), d.Mistake))],
            sets.Count == 0 ? [] : sets[0], Ids(ask.Near), Labelled: ask.Take is HandoverTake.Days or HandoverTake.Speaker), sets);
    }
}
