using System.Text.Json;
using Lyntai.Agents;
using Lyntai.Providers.Basic;

namespace Lyntai.Providers.Acp;

/// <summary>A session's settings as the agent last stated them, whole: its options, its modes and the mode it is in. The protocol
/// states a mode in two places, the older list of modes and an option of category <c>mode</c>, and an agent may use either or both;
/// a statement in one moves the other here.</summary>
internal sealed record AcpSettings(IReadOnlyList<AcpModelOption> Options, IReadOnlyList<AgentOfferedMode> Modes, string? ModeId)
{
    public static AcpSettings None { get; } = new([], [], null);

    /// <summary>Whether there is anything to set.</summary>
    public bool Offers => Options.Count > 0 || Modes.Count > 0;

    /// <summary>What an open's answer states.</summary>
    public static AcpSettings Read(JsonElement open)
    {
        var options = AcpModelOption.ReadAll(open) ?? [];
        var modes = new List<AgentOfferedMode>();
        string? mode = null;
        if (WireJson.Object(open, "modes") is { } holder)
        {
            mode = WireJson.String(holder, "currentModeId");
            if (WireJson.Array(holder, "availableModes") is { } available)
            {
                foreach (var one in available.EnumerateArray())
                    if (WireJson.String(one, "id") is { Length: > 0 } id) modes.Add(new AgentOfferedMode(id, WireJson.String(one, "name")));
            }
        }
        return new AcpSettings(options, modes, mode ?? AcpModelOption.Find(options, AcpModelOption.ModeCategory)?.Current);
    }

    public AcpModelOption? Find(string category) => AcpModelOption.Find(Options, category);

    /// <summary>Whether the mode is set through the option: only one that offers the word is, else the list of modes is asked.</summary>
    public bool ModeIsOption(string mode) => Find(AcpModelOption.ModeCategory)?.Offered.Contains(mode) == true;

    public bool OffersMode(string mode) => ModeIsOption(mode) || Modes.Any(m => m.Id == mode);

    /// <summary>What the setting stands at, read where <paramref name="wanted"/> would be set.</summary>
    public string? Now(string category, string wanted) =>
        category == AcpModelOption.ModeCategory && !ModeIsOption(wanted) ? ModeId : Find(category)?.Current;

    /// <summary>The settings after a statement that lists every option: it replaces them all. One that lists none changes nothing.</summary>
    public AcpSettings Restated(JsonElement holder)
    {
        if (AcpModelOption.ReadAll(holder) is not { } options) return this;
        var restated = this with { Options = options };
        return restated with { ModeId = restated.StatedMode ?? (Modes.Count == 0 ? null : ModeId) };
    }

    /// <summary>The mode the options state, or null when they state none: an agent that lists its modes apart need not repeat the mode
    /// among its options, and an option that shares no word with that list is about something else.</summary>
    public string? StatedMode =>
        Find(AcpModelOption.ModeCategory) is { } option
        && (Modes.Count == 0 || Modes.Any(m => m.Id == option.Current || option.Offered.Contains(m.Id)))
            ? option.Current
            : null;

    /// <summary>The settings after one of them moved alone.</summary>
    public AcpSettings With(string category, string value)
    {
        var isMode = category == AcpModelOption.ModeCategory;
        var moved = Find(category) is { } option && (!isMode || option.Offered.Contains(value)) ? option : null;
        return this with
        {
            Options = moved is null ? Options : [.. Options.Select(o => ReferenceEquals(o, moved) ? o with { Current = value } : o)],
            ModeId = isMode ? value : ModeId,
        };
    }

    public bool Same(AcpSettings other) =>
        ModeId == other.ModeId && Modes.SequenceEqual(other.Modes)
        && Options.Count == other.Options.Count && Options.Zip(other.Options).All(pair => pair.First.Same(pair.Second));
}
