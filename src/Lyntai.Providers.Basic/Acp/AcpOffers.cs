using Lyntai.Agents;

namespace Lyntai.Providers.Acp;

/// <summary>A session's settings as a host is shown them (<see cref="AgentOffers"/>): every option (its category, id, current value
/// and values) and every mode, each list cut to <see cref="Max"/> entries.</summary>
internal static class AcpOffers
{
    /// <summary>The bound on every list, the one the refusal diagnostic's list of models already keeps.</summary>
    public const int Max = 25;

    public static AgentOffers Of(AcpSettings settings) => new(
        [.. settings.Options.Take(Max).Select(o => new AgentOfferedOption(o.Category, o.Id, o.Current, [.. o.Offered.Take(Max)]))],
        [.. settings.Modes.Take(Max)],
        settings.ModeId,
        settings.Options.Count > Max || settings.Modes.Count > Max || settings.Options.Take(Max).Any(o => o.Offered.Count > Max));
}
