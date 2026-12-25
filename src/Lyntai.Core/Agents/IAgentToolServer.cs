using Lyntai.Inference;

namespace Lyntai.Agents;

/// <summary>Offers the application's registered <see cref="ITool"/>s to an agent that runs its own loop, which sees none of them by
/// itself: an <see cref="IAgentSession"/> or an <see cref="IAgentRun"/> reaches only the MCP servers its options name. So an agent
/// that takes over can read the memory the last one read, and act through the same methods, whoever made it.
/// <para>Registered by the MCP package (<c>AddMcpToolHost</c>); the same guards and approvers stand before a call as in the
/// application's own loop.</para></summary>
public interface IAgentToolServer
{
    /// <summary>Serve the tools until the result is disposed. Take one for each turn, or for the life of a kept run: it answers the one
    /// agent process it is handed to.</summary>
    /// <param name="consumer">Which consumer the tools are chosen for, and named to an approver as.</param>
    /// <param name="ct">Cancellation.</param>
    Task<ServedTools> ServeAsync(string consumer = ProviderConsumers.Default, CancellationToken ct = default);
}

/// <summary>The application's tools, being served.</summary>
/// <param name="servers">What an agent is told to reach them by.</param>
/// <param name="stop">Stops serving.</param>
public sealed class ServedTools(IReadOnlyList<AgentMcpServer> servers, Func<ValueTask>? stop = null) : IAsyncDisposable
{
    /// <summary>For <see cref="AgentSessionOptions.McpServers"/>; empty when the consumer has no tool. Naming a server makes its tools
    /// reachable and approves none of them: that stays the agent's own gate (<see cref="AgentMcpServer"/>).</summary>
    public IReadOnlyList<AgentMcpServer> Servers => servers;

    /// <inheritdoc />
    public ValueTask DisposeAsync() => stop?.Invoke() ?? ValueTask.CompletedTask;
}
