using System.Runtime.CompilerServices;
using Lyntai.Agents;
using Lyntai.Inference;
using Lyntai.Tools.Mcp;
using ModelContextProtocol.Client;

namespace Lyntai.EmbeddedAssistant;

/// <summary>What the stand-in agent does next.</summary>
public abstract record AgentAct
{
    /// <summary>Call one of the application's tools, over the server it was named.</summary>
    public sealed record Call(string Tool, string Arguments) : AgentAct;

    /// <summary>Call one, and call it again before it has answered, as an agent does whose own time limit passed while a person was thinking.</summary>
    public sealed record Twice(string Tool, string Arguments) : AgentAct;

    /// <summary>Use a tool of its own, which the application never hears of; with no answer it was cut off in it.</summary>
    public sealed record Own(string Name, string Arguments, string? Answer) : AgentAct;

    /// <summary>State its list of what is left.</summary>
    public sealed record List(params PlanEntry[] Entries) : AgentAct;

    /// <summary>End with an answer.</summary>
    public sealed record Say(string Text) : AgentAct;

    /// <summary>End because its account has reached its limit.</summary>
    public sealed record Limit : AgentAct;
}

/// <summary>An agent of another maker, played in this process, so the sample needs none installed. It runs a loop of its own, knows the words
/// it is handed and nothing else, and reaches the application over MCP, as a real one does.</summary>
public sealed class StandInAgent(Func<AgentSessionOptions, IReadOnlyList<string>, CancellationToken, Task<AgentAct>> next) : IAgentSession
{
    /// <summary>One that answers by the same rules as the stand-in model.</summary>
    public static StandInAgent WithTheRules { get; } = new((turn, results, _) => Task.FromResult<AgentAct>(StandInModel.Decide(turn.Prompt, results) switch
    {
        (null, var answer) => new AgentAct.Say(answer),
        (var tool, var arguments) => new AgentAct.Call(tool, arguments),
    }));

    /// <summary>What it does next, from what it was handed and what the application's tools have answered since.</summary>
    public Task<AgentAct> Next(AgentSessionOptions turn, IReadOnlyList<string> results, CancellationToken ct) => next(turn, results, ct);

    public async IAsyncEnumerable<AgentStreamEvent> StreamAsync(AgentSessionOptions options, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var session = $"stand-in-{Guid.NewGuid():N}";
        yield return new SessionStarted(session);
        var server = options.McpServers.Single();
        await using var client = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(server.Url!), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {server.AuthToken}" },
        }), cancellationToken: ct);
        var tools = await McpToolset.FromClientAsync(client, ct: ct);

        var results = new List<string>();
        for (var step = 1; ; step++)
        {
            switch (await next(options, results, ct))
            {
                case AgentAct.Call call:
                    yield return new ToolCall($"mcp__{server.Name}__{call.Tool}", call.Arguments, $"{session}-{step}");
                    results.Add(await tools.Single(t => t.Name == call.Tool).InvokeAsync(call.Arguments, ct));
                    yield return new ToolResult($"{session}-{step}", results[^1], ToolObservations.IsError(results[^1]));
                    break;
                case AgentAct.Twice twice:
                    var given = tools.Single(t => t.Name == twice.Tool);
                    yield return new ToolCall($"mcp__{server.Name}__{twice.Tool}", twice.Arguments, $"{session}-{step}");
                    var both = await Task.WhenAll(given.InvokeAsync(twice.Arguments, ct), given.InvokeAsync(twice.Arguments, ct));
                    results.Add(both[^1]);
                    yield return new ToolResult($"{session}-{step}", results[^1], ToolObservations.IsError(results[^1]));
                    break;
                case AgentAct.Own own:
                    yield return new ToolCall(own.Name, own.Arguments, $"{session}-{step}");
                    if (own.Answer is { } answer) yield return new ToolResult($"{session}-{step}", answer, false);
                    break;
                case AgentAct.List list:
                    yield return new PlanUpdated(list.Entries);
                    break;
                case AgentAct.Say said:
                    yield return new SessionEnded(ProviderVerdict.Ok, false, null, session, said.Text, null);
                    yield break;
                case AgentAct.Limit:
                    yield return new SessionEnded(ProviderVerdict.RateLimited, true, null, session, null, "The account has reached its limit.")
                    {
                        Failure = new AgentFailure(AgentFailureKind.Limit, "stand-in") { Delivery = AgentDelivery.Uncertain },
                    };
                    yield break;
            }
        }
    }
}

/// <summary>Registers the stand-in as any other agent is.</summary>
public static class StandInAgentExtensions
{
    public static LyntaiBuilder AddStandInAgent(this LyntaiBuilder builder, string id, StandInAgent? agent = null)
    {
        var what = new AgentProviderDescriptor
        {
            Id = id,
            Doors = [new AgentDoor { Id = "stand-in", Kind = "stand-in", Abilities = [new(AgentAbilities.McpServers, AgentSupport.Supported, AgentAbilitySource.Declared),
                new(AgentAbilities.Resume, AgentSupport.Supported, AgentAbilitySource.Declared)] }],
        };
        return builder.AddAgentProvider(what, _ => new AgentProvider(what, _ => agent ?? StandInAgent.WithTheRules));
    }
}
