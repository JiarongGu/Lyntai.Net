using System.Text.Json;
using System.Text.Json.Nodes;
using Lyntai.Agents;

namespace Lyntai.Providers.Acp;

/// <summary>What an <see cref="IAgentRun"/> over the Agent Client Protocol has beside it, found by type test on every run this door
/// opens: the agent's own answers to the handshake, and the methods an agent adds beside the protocol. The door carries those and
/// reads none of them: what one means, and whether this agent has it, is the host's to know.
/// <para><b>The agent's notifications</b> reach a host through <see cref="IAcpExtensionReader.ReadNotification"/>, and what a reader made of
/// one is told once: among the running turn's events, in the order the agent wrote them, or on <see cref="BetweenTurns"/> while none runs.</para></summary>
public interface IAcpAgentRun : IAgentRun
{
    /// <summary>The <c>result</c> the agent answered <c>initialize</c> with, whole: its capabilities, its version, its <c>_meta</c>. Null
    /// where it answered none.</summary>
    JsonElement? InitializeResult { get; }

    /// <summary>The <c>result</c> that opened the session, whole and as it was then; <see cref="IAgentRun.Offers"/> is what its settings
    /// are now. Null where the agent answered none.</summary>
    JsonElement? OpenResult { get; }

    /// <summary>What readers made of the notifications read while no turn ran, and the replies that came then, in the order the agent wrote
    /// them. It begins with the process, so what came during the open is here, and it completes with the run. One reader; an event not read is
    /// held for as long as the run lives.</summary>
    IAsyncEnumerable<AgentStreamEvent> BetweenTurns { get; }

    /// <summary>Send the agent a request of the host's own, in a turn or between two. It is written behind every frame already sent, and
    /// its answer ends no turn. Requests made one after another are sent in that order.
    /// <para><b>The reply is told twice</b>: by the task, and as an event in its place among the others, for a host that must have read
    /// what came before it. It is the same object, and its <see cref="AcpExtensionReply.Request"/> is the one given here.</para>
    /// <para><b>An error the agent answers and a run that is over are replies, never a throw.</b> No clock is armed: the wait ends with the
    /// answer, with <paramref name="ct"/> or with the run.</para></summary>
    /// <param name="request">What to ask.</param>
    /// <param name="ct">Gives the request up: the task is cancelled and a late answer is dropped, from the events too. The agent is not
    /// told, since the protocol has no word every agent knows for it, and the turn goes on.</param>
    Task<AcpExtensionReply> RequestAsync(AcpExtensionRequest request, CancellationToken ct = default);
}

/// <summary>One request of a host's own to an agent. The object itself is how a reply is matched to it, so make one for each.</summary>
public sealed class AcpExtensionRequest
{
    private const string Steering = "_session/steering";

    /// <param name="method">The method, which begins with <c>_</c>: the protocol keeps those names for what an agent adds, and every
    /// other one is the door's to send.</param>
    /// <param name="parameters">The <c>params</c>, copied here and sent as given; null sends none. The door adds nothing, so a method
    /// that wants the session's id is given <see cref="IAgentRun.SessionId"/>.</param>
    /// <exception cref="ArgumentException">A <paramref name="method"/> without the <c>_</c>, or <c>_session/steering</c>, which is
    /// <see cref="IAgentRunSteering"/>'s.</exception>
    public AcpExtensionRequest(string method, JsonObject? parameters = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        if (method[0] != '_')
            throw new ArgumentException($"'{method}' is not an extension's method: those begin with '_', and the protocol's own are the door's to send.", nameof(method));
        if (method == Steering)
            throw new ArgumentException($"{Steering} is sent by {nameof(IAgentRunSteering)}, which keeps the turn's state with it.", nameof(method));
        Method = method;
        ParametersJson = parameters?.ToJsonString();
    }

    /// <summary>The method asked.</summary>
    public string Method { get; }

    internal string? ParametersJson { get; }
}

/// <summary>What became of an <see cref="AcpExtensionRequest"/>. Exactly one of <see cref="Result"/>, <see cref="Error"/> and
/// <see cref="Unanswered"/> is set.</summary>
/// <param name="Request">The request this is about, the same object.</param>
public sealed record AcpExtensionReply(AcpExtensionRequest Request) : AgentStreamEvent
{
    /// <summary>What the agent answered, of any JSON kind, a JSON null among them.</summary>
    public JsonElement? Result { get; init; }

    /// <summary>The JSON-RPC error the agent answered; <c>-32601</c> is an agent without the method.</summary>
    public JsonElement? Error { get; init; }

    /// <summary>Why there is no answer: the run was over, or ended first.</summary>
    public string? Unanswered { get; init; }
}

/// <summary>A notification of an agent's own as it was written, for a reader that passes one on whole
/// (<see cref="IAcpExtensionReader.ReadNotification"/>). A host whose reader makes an event of its own needs none of these.</summary>
/// <param name="Method">The method.</param>
/// <param name="Parameters">Its <c>params</c>, copied here, so it outlives the line it was read from.</param>
public sealed record AcpExtensionNotification(string Method, JsonElement Parameters) : AgentStreamEvent
{
    /// <summary>Its <c>params</c>; of kind <see cref="JsonValueKind.Undefined"/> where the agent sent none.</summary>
    public JsonElement Parameters { get; } = Parameters.ValueKind == JsonValueKind.Undefined ? default : Parameters.Clone();
}
