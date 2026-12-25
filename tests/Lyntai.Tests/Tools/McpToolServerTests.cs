using Lyntai.Agents;
using Lyntai.Memory;
using Lyntai.Tools.Mcp;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;

namespace Lyntai.Tests.Tools;

/// <summary>The application's tools, reached by an agent that runs its own loop through the servers its turn names. Read with the MCP
/// client an agent would bring; no agent and no model.</summary>
public class McpToolServerTests
{
    private static ServiceProvider Host(Action<LyntaiBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddLyntai(configure);
        return services.BuildServiceProvider();
    }

    private static Task<McpClient> Connect(AgentMcpServer server, string? token = null) => McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
    {
        Endpoint = new Uri(server.Url!), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {token ?? server.AuthToken}" },
    }));

    private static ITool Tool(string name, Func<string>? answer = null) => new FunctionTool(name, (_, _) => Task.FromResult(answer?.Invoke() ?? name), name);

    [Fact]
    public async Task Whoever_takes_over_looks_things_up_in_the_memory_the_last_one_had_and_reads_where_they_come_from()
    {
        await using var sp = Host(b => b.UseInMemoryStorage().AddMemory("notes").AddMcpToolHost()
            .AddMemoryTools("notes", "hall", lookupTool: true, showMetadata: ["source"]));
        await sp.GetRequiredService<IMemoryEngineFactory>().Get("notes").RememberAsync(new("hall", "rules", "The hall wants a deposit of 80.",
            Metadata: new Dictionary<string, string> { ["source"] = "letter of 3 March", ["host-only"] = "hunter2" }));

        await using var served = await sp.GetRequiredService<IAgentToolServer>().ServeAsync();
        var server = Assert.Single(served.Servers);
        Assert.Equal(("lyntai", McpTransport.Http), (server.Name, server.Transport));
        await using var client = await Connect(server);
        var tools = await McpToolset.FromClientAsync(client);

        var found = await tools.Single(t => t.Name == "notes_lookup").InvokeAsync("""{"query":"hall deposit"}""");
        Assert.Contains("deposit of 80", found);
        Assert.Contains("letter of 3 March", found);
        Assert.DoesNotContain("hunter2", found);
        var reference = System.Text.RegularExpressions.Regex.Match(found, "\"ref\":\"([^\"]+)\"").Groups[1].Value;
        Assert.Contains("letter of 3 March", await tools.Single(t => t.Name == "notes_expand").InvokeAsync($$"""{"ref":"{{reference}}"}"""));
        Assert.Contains("letter of 3 March", await tools.Single(t => t.Name == "notes_recall").InvokeAsync("""{"query":"hall deposit"}"""));
    }

    [Fact]
    public async Task What_a_host_did_not_name_of_an_entrys_metadata_is_never_told()
    {
        await using var sp = Host(b => b.UseInMemoryStorage().AddMemory("notes").AddMemoryTools("notes", "hall", lookupTool: true));
        await sp.GetRequiredService<IMemoryEngineFactory>().Get("notes").RememberAsync(new("hall", "rules", "The hall wants a deposit.",
            Metadata: new Dictionary<string, string> { ["source"] = "letter of 3 March" }));

        foreach (var tool in sp.GetServices<ITool>().Where(t => t.Name is "notes_lookup" or "notes_recall"))
        {
            var found = await tool.InvokeAsync("""{"query":"hall deposit"}""");
            Assert.Contains("deposit", found);
            Assert.DoesNotContain("metadata", found);
        }
    }

    [Fact]
    public async Task A_consumer_gets_the_tools_it_is_mapped_to_and_no_server_when_that_is_none()
    {
        await using var sp = Host(b => b.AddTool(_ => Tool("read")).AddTool(_ => Tool("book"))
            .AddMcpToolHost(o => { o.ServerName = "hall"; o.ToolsByConsumer["guest"] = ["read"]; o.ToolsByConsumer["nobody"] = []; }));
        var tools = sp.GetRequiredService<IAgentToolServer>();

        await using var all = await tools.ServeAsync();
        await using var guest = await tools.ServeAsync("guest");
        await using var nobody = await tools.ServeAsync("nobody");

        Assert.Empty(nobody.Servers);
        Assert.Equal("hall", guest.Servers[0].Name);
        await using var a = await Connect(all.Servers[0]);
        await using var g = await Connect(guest.Servers[0]);
        Assert.Equal(["book", "read"], (await McpToolset.FromClientAsync(a)).Select(t => t.Name).Order());
        Assert.Equal(["read"], (await McpToolset.FromClientAsync(g)).Select(t => t.Name));
        await Assert.ThrowsAnyAsync<Exception>(() => Connect(all.Servers[0], guest.Servers[0].AuthToken));   // each has a token of its own
    }

    [Fact]
    public async Task An_approver_stands_before_a_call_made_from_outside_and_is_told_for_whom()
    {
        var ran = false;
        var asked = new List<string>();
        await using var sp = Host(b => b.AddTool(_ => Tool("book", () => { ran = true; return "booked"; })).AddToolApprover(_ => new No(asked)).AddMcpToolHost());

        await using var served = await sp.GetRequiredService<IAgentToolServer>().ServeAsync("newcomer");
        await using var client = await Connect(served.Servers[0]);
        var told = await (await McpToolset.FromClientAsync(client)).Single().InvokeAsync("{}");

        Assert.False(ran);
        Assert.Contains("ask Mei first", told);
        Assert.Equal(["newcomer:book"], asked);
    }

    [Fact]
    public async Task Nothing_is_served_once_it_is_let_go()
    {
        await using var sp = Host(b => b.AddTool(_ => Tool("read")).AddMcpToolHost());
        var served = await sp.GetRequiredService<IAgentToolServer>().ServeAsync();
        await served.DisposeAsync();
        await served.DisposeAsync();

        await Assert.ThrowsAnyAsync<Exception>(() => Connect(served.Servers[0]));
    }

    private sealed class No(List<string> asked) : IToolApprover
    {
        public Task<ToolApprovalResult> ApproveAsync(ToolApprovalRequest call, CancellationToken ct = default)
        {
            asked.Add($"{call.Consumer}:{call.ToolName}");
            return Task.FromResult(ToolApprovalResult.Deny("ask Mei first"));
        }
    }
}
