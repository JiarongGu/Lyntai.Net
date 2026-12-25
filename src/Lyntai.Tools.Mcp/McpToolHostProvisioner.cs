using System.Security.Cryptography;
using Lyntai.Agents;
using Lyntai.Processes;

namespace Lyntai.Tools.Mcp.Hosting;

/// <summary>The registered <see cref="ITool"/>s as this package hosts them: which ones a consumer is mapped to in
/// <see cref="McpToolHostOptions.ToolsByConsumer"/> (all of them when unmapped), behind the guard rail and the approvers. The one place
/// both doors over the host start it from: a CLI completion's (<see cref="McpToolHostProvisioner"/>) and an agent session's
/// (<see cref="McpToolServer"/>).</summary>
internal sealed class HostedTools(
    IEnumerable<ITool> tools, McpToolHostOptions options, Lyntai.Guards.IGuardRail? guards = null,
    Microsoft.Extensions.Logging.ILogger? logger = null, IEnumerable<IToolApprover>? approvers = null)
{
    // the tools and the map are read — and checked — once, when this is built: the DI tool collection is fixed by then, and the
    // map is COPIED, so a list the caller still holds cannot gain an unchecked name
    private readonly (IReadOnlyList<ITool> Tools, Dictionary<string, string[]> ByConsumer) _checked =
        Check(tools, options.ToolsByConsumer);

    private readonly IReadOnlyList<IToolApprover> _approvers = [.. approvers ?? []];

    public IReadOnlyList<ITool> All => _checked.Tools;

    /// <summary>The tiering every *ByConsumer map here uses: the consumer's own entry, then "default", then every tool.</summary>
    public IReadOnlyList<ITool> For(string consumer) =>
        _checked.ByConsumer.TryGetValue(consumer, out var names)
        || _checked.ByConsumer.TryGetValue(Lyntai.Inference.ProviderConsumers.Default, out names)
            ? [.. _checked.Tools.Where(t => names.Contains(t.Name, StringComparer.Ordinal))]
            : _checked.Tools;

    /// <summary>Start a host over these tools, with a bearer token of its own. The rail and the approvers travel with the tools: this is
    /// a second door onto the same instances the in-process tool loop runs, and a gate enforced on one door only is not enforced.</summary>
    public async Task<(McpToolHost Host, string Token)> StartAsync(IReadOnlyList<ITool> chosen, string consumer, CancellationToken ct)
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        return (await McpToolHost.StartAsync(chosen, token, options, guards, logger, _approvers, consumer, ct).ConfigureAwait(false), token);
    }

    /// <summary>The registered tools and a copy of <see cref="McpToolHostOptions.ToolsByConsumer"/>, after refusing
    /// a null list and a name no registered tool has — naming the consumer key that held it, since a typo would
    /// otherwise host a smaller set than configured, silently.</summary>
    private static (IReadOnlyList<ITool>, Dictionary<string, string[]>) Check(
        IEnumerable<ITool> tools, Dictionary<string, IReadOnlyList<string>> toolsByConsumer)
    {
        var list = tools.ToList();
        var byConsumer = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        List<string> refused = [];
        foreach (var (consumer, names) in toolsByConsumer)
        {
            byConsumer[consumer] = names is null
                ? throw new InvalidOperationException($"McpToolHostOptions.ToolsByConsumer[\"{consumer}\"] is null; "
                    + "an empty list hosts none of the tools.")
                : [.. names];
            var unknown = byConsumer[consumer]
                .Where(n => !list.Any(t => string.Equals(t.Name, n, StringComparison.Ordinal)))
                .Distinct(StringComparer.Ordinal).ToList();
            if (unknown.Count > 0)
                refused.Add($"ToolsByConsumer[\"{consumer}\"] names {string.Join(", ", unknown.Select(n => $"'{n}'"))}");
        }
        if (refused.Count > 0)
            throw new InvalidOperationException(
                $"McpToolHostOptions.{string.Join("; ", refused)}, which no registered ITool has; registered: "
                + $"{string.Join(", ", list.Select(t => t.Name))}.");
        return (list, byConsumer);
    }
}

/// <summary>Serves the registered tools to an agent session or run, named to it as one more MCP server.</summary>
internal sealed class McpToolServer(HostedTools tools, McpToolHostOptions options) : IAgentToolServer
{
    public async Task<ServedTools> ServeAsync(string consumer = Lyntai.Inference.ProviderConsumers.Default, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(consumer);
        var chosen = tools.For(consumer);
        if (chosen.Count == 0) return new ServedTools([]);
        var (host, token) = await tools.StartAsync(chosen, consumer, ct).ConfigureAwait(false);
        return new ServedTools([AgentMcpServer.Http(options.ServerName, host.Url, token)], host.DisposeAsync);
    }
}

/// <summary>
/// The provider-neutral <see cref="ICliToolProvisioner"/>: on each CLI invocation it stands up an <see cref="McpToolHost"/>
/// exposing the tools of its consumer (<see cref="HostedTools"/>), asks the <see cref="IMcpCliConnector"/> for the CLI args that point
/// at it, and returns a session that stops the host and deletes every temp file the connector wrote. With no tools registered it's a
/// no-op (no host, no args, connector never consulted), so the CLI runs exactly as before.
/// </summary>
internal sealed class McpToolHostProvisioner(
    IEnumerable<ITool> tools, IMcpCliConnector connector, McpToolHostOptions options,
    Lyntai.Guards.IGuardRail? guards = null,
    Microsoft.Extensions.Logging.ILogger<McpToolHostProvisioner>? logger = null,
    IEnumerable<IToolApprover>? approvers = null) : ICliToolProvisioner
{
    private readonly HostedTools _tools = new(tools, options, guards, logger, approvers);

    public Task<CliToolSession> ProvisionAsync(CancellationToken ct = default) =>
        HostAsync(_tools.All, Lyntai.Inference.ProviderConsumers.Default, ct);

    public Task<CliToolSession> ProvisionAsync(CliToolRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return HostAsync(_tools.For(request.Request.Consumer), request.Request.Consumer, ct);
    }

    private async Task<CliToolSession> HostAsync(IReadOnlyList<ITool> toolList, string consumer, CancellationToken ct)
    {
        if (toolList.Count == 0) return new CliToolSession([]);

        var (host, token) = await _tools.StartAsync(toolList, consumer, ct).ConfigureAwait(false);

        // every path the connector asks for is tracked HERE, so cleanup can't be forgotten by a connector
        var tempFiles = new List<string>();
        try
        {
            var context = new McpCliContext(
                new McpEndpoint(host.Url, token, options.ServerName),
                (kind, content) =>
                {
                    // a connector file typically carries the loopback bearer token
                    var path = OwnerOnlyTempFile.Write(kind, content);
                    tempFiles.Add(path);
                    return path;
                });

            var args = await connector.BuildArgsAsync(context, ct).ConfigureAwait(false);

            return new CliToolSession(args, async () =>
            {
                await host.DisposeAsync().ConfigureAwait(false);
                foreach (var path in tempFiles) OwnerOnlyTempFile.TryDelete(path);
            });
        }
        catch
        {
            // never leak the started host (or a half-written temp file) if the connector throws
            await host.DisposeAsync().ConfigureAwait(false);
            foreach (var path in tempFiles) OwnerOnlyTempFile.TryDelete(path);
            throw;
        }
    }
}
