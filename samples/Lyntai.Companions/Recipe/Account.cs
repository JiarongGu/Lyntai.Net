using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Lyntai.Memory;

namespace Lyntai.Companions;

/// <summary>What an understanding keeps in its re-check, a line for each saying it rests on: the words, and what had become of them when
/// the companion last thought it over. It names the correction rather than a time, because a correction may be dated back to when the
/// words were said.</summary>
internal sealed record Citation(MemoryRef Words, string Considered)
{
    private const string Mark = "rests-on";
    private const string Withdrawn = "-withdrawn";
    private const string Erased = "erased";

    public static IReadOnlyList<Citation> Read(string? recheck) =>
        [.. (recheck?.Split('\n') ?? []).Select(line => line.Split(' ', 4) is [Mark, var id, var considered, var engine]
            ? new Citation(new(engine, id), considered) : null).OfType<Citation>()];

    // the engine last: its name may hold a space
    public static string Write(IEnumerable<Citation> cited) =>
        string.Join('\n', cited.Select(c => $"{Mark} {c.Words.Id} {c.Considered} {c.Words.Engine}"));

    public static string StateOf(IReadOnlyList<Saying> said) =>
        said is [.., var last] ? last.Entry.Reference.Id + (last.Stands ? "" : Withdrawn) : Erased;

    /// <summary>The saying a state names, among the words and their corrections.</summary>
    public static Saying? Seen(IReadOnlyList<Saying> said, string state) =>
        said.FirstOrDefault(s => s.Entry.Reference.Id == Plain(state));

    public bool Names(MemoryRef said) => said.Engine == Words.Engine && (said.Id == Words.Id || said.Id == Plain(Considered));

    private static string Plain(string state) => state.EndsWith(Withdrawn, StringComparison.Ordinal) ? state[..^Withdrawn.Length] : state;
}

/// <summary>How an understanding came to be and why it was kept, under one key of its entry's metadata, so that it lands in the change that
/// stores the entry. Entries are named by id: they are all of the companion's own engine.</summary>
/// <param name="Source">The time of thinking it came from.</param>
/// <param name="Why">Why the companion made this of the words.</param>
/// <param name="Effects">What it took from each saying, by the saying's id.</param>
/// <param name="Because">The companion's own entries behind it.</param>
/// <param name="Before">The understanding it replaced.</param>
/// <param name="Line">Every source used on the way here, so that one is found without opening what came before.</param>
/// <param name="Kept">Each time it was kept.</param>
internal sealed record Account(string Source, string? Why = null, IReadOnlyDictionary<string, string>? Effects = null,
    IReadOnlyList<string>? Because = null, string? Before = null, IReadOnlyList<string>? Line = null, IReadOnlyList<KeptNote>? Kept = null)
{
    private const string Key = "understanding";

    public IEnumerable<string> Sources => [.. Line ?? [], Source, .. (Kept ?? []).Select(k => k.Source)];

    public static Account Of(MemoryItem entry) =>
        entry.Metadata?.GetValueOrDefault(Key) is { } json && JsonSerializer.Deserialize(json, AccountJson.Plain.Account) is { } read
            ? read : new(entry.Occurrence ?? "");

    public IReadOnlyDictionary<string, string> In(IReadOnlyDictionary<string, string>? metadata) =>
        new Dictionary<string, string>(metadata ?? new Dictionary<string, string>()) { [Key] = JsonSerializer.Serialize(this, AccountJson.Plain.Account) };
}

/// <param name="Source">Which time it was.</param>
/// <param name="Why">Why it was kept.</param>
/// <param name="Seen">What had become of each saying, in the order of the citations.</param>
/// <param name="Because">The companion's own entries behind the decision.</param>
internal sealed record KeptNote(string Source, string Why, IReadOnlyList<string> Seen, IReadOnlyList<string>? Because = null);

[JsonSerializable(typeof(Account))]
internal sealed partial class AccountJson : JsonSerializerContext
{
    // the words of a companion stay readable in the file, whatever its language
    public static AccountJson Plain { get; } = new(new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });
}
