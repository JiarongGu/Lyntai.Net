using System.Globalization;
using System.Text.Json;
using Lyntai.Agents;
using Lyntai.Inference;
using Lyntai.Providers.Basic;

namespace Lyntai.Providers.Acp;

/// <summary>How the ACP door reads a failure: the JSON-RPC code ACP defines, then what the door's
/// <see cref="IAcpExtensionReader"/>s read from the agent's own fields, then the agent's words only where no field
/// said, and never the agent's message text as a classification of its own. What the two agents measured put in
/// those fields is in <see cref="AcpExtensionReaders"/>.</summary>
internal static class AcpFailure
{
    /// <summary>The JSON-RPC code ACP gives an agent that wants a sign-in first.</summary>
    public const int AuthRequiredCode = -32000;

    // a vendor's sentence is a line or two (the longest recorded is 199 characters), a model's answer mostly is not
    private const int LongestSentence = 400;

    /// <summary>Whether an error's words are the model's own answer and no word of the agent's or its service's: claude-agent-acp
    /// answers some turns with the whole of the last message as the error's (recorded: code -32603, no data, 942 and 1627 characters),
    /// and an answer that writes about a limit or a sign-in states neither. A short one is still read, since the agent
    /// streams its own limit sentence as a message too.</summary>
    /// <param name="words">The error's words.</param>
    /// <param name="said">What the turn's messages said.</param>
    public static bool IsAnswer(string words, string? said)
    {
        const string wrapper = "Internal error: ";
        var own = words.StartsWith(wrapper, StringComparison.Ordinal) ? words[wrapper.Length..] : words;
        return own.Length > LongestSentence && said is not null && said.EndsWith(own, StringComparison.Ordinal);
    }

    /// <summary>A JSON-RPC error read as a failure.</summary>
    /// <param name="error">The response's <c>error</c> object.</param>
    /// <param name="extensions">The readers, and the failures they held from the turn's updates.</param>
    /// <param name="time">The clock a sentence's time is read against.</param>
    /// <param name="words">The door's words for it, for the terminal's diagnostic.</param>
    /// <param name="said">What the turn's messages said, which its error's words may only repeat (<see cref="IsAnswer"/>).</param>
    public static AgentFailure FromError(JsonElement error, AcpExtensionSet extensions, TimeProvider time, out string words, string? said = null)
    {
        var code = WireJson.Int32(error, "code");
        var message = WireJson.String(error, "message") ?? (error.ValueKind == JsonValueKind.String ? error.GetString() : null);
        var data = WireJson.Object(error, "data") ?? default;
        var detail = WireJson.String(data, "message");
        words = Words(message, detail);

        var readings = new List<AgentFailure?>(extensions.Held);
        readings.AddRange(extensions.ReadError(error));
        // the code ACP defines for an agent that wants a sign-in first states exactly that
        var by = string.Create(CultureInfo.InvariantCulture, $"acp.error.code={code}");   // the culture would print -32000 with U+2212
        readings.Add(code == AuthRequiredCode ? AgentFailureReading.Access(by, AccessReason.SignInAgain) : null);
        return AgentFailureReading.Merge(readings, IsAnswer(words, said) ? null : ProviderVerdictClassifier.ReadAgentFailure(words, time), by);
    }

    /// <summary>A turn the agent ended normally that says, as a field, that it failed.</summary>
    /// <param name="stated">What the readers stated; at least one.</param>
    /// <param name="extensions">The readers, and the failures they held from the turn's updates.</param>
    /// <param name="time">The clock a sentence's time is read against.</param>
    /// <param name="words">The first words a reader gave, for the terminal's diagnostic.</param>
    public static AgentFailure FromStatedEnd(
        IReadOnlyList<AcpStatedFailure> stated, AcpExtensionSet extensions, TimeProvider time, out string? words)
    {
        words = stated.Select(s => s.Words).FirstOrDefault(w => !string.IsNullOrEmpty(w));
        var readings = new List<AgentFailure?>(extensions.Held);
        readings.AddRange(stated.Select(s => s.Failure));
        return AgentFailureReading.Merge(readings, ProviderVerdictClassifier.ReadAgentFailure(words, time), stated[0].By);
    }

    public static ProviderVerdict VerdictOf(AgentFailure failure, string? words) =>
        ProviderVerdictClassifier.FromAgentFailure(failure, words);

    /// <summary>An error's words alone, for an answer no failure is read from (a steer's).</summary>
    public static string Words(JsonElement error) =>
        Words(WireJson.String(error, "message") ?? (error.ValueKind == JsonValueKind.String ? error.GetString() : null),
            WireJson.Object(error, "data") is { } data ? WireJson.String(data, "message") : null);

    private static string Words(string? message, string? detail) =>
        (message, detail) switch
        {
            (null or "", _) => detail ?? "",
            (_, null or "") => message,
            _ => message.Contains(detail, StringComparison.Ordinal) ? message : $"{message}: {detail}",
        };
}
