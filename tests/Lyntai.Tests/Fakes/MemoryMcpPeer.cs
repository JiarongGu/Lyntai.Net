using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Lyntai.Tests.Fakes;

/// <summary>A real MCP server and a real client joined by two in-memory pipes, counting what the client asked. Its tools list on
/// two pages and answer what an application cares about and a model is not shown: a title, a flag, a real failure, files.</summary>
internal sealed class MemoryMcpPeer : IAsyncDisposable
{
    public static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47];
    public static readonly byte[] Wav = [1, 2, 3];
    public static readonly byte[] Pdf = [.. Enumerable.Range(0, 2048).Select(i => (byte)i)];

    private readonly CancellationTokenSource _stop = new();
    private readonly McpServer _server;
    private readonly Task _serving;
    private readonly TaskCompletionSource _second = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _listRequests;

    private MemoryMcpPeer(McpServer server)
    {
        _server = server;
        _serving = server.RunAsync(_stop.Token);
    }

    public McpClient Client { get; private set; } = null!;

    /// <summary>How many pages of the tool list were asked for; one whole listing is two.</summary>
    public int ListRequests => _listRequests;

    /// <summary>The name each call arrived under, in the order they arrived.</summary>
    public ConcurrentQueue<string> Calls { get; } = new();

    public static async Task<MemoryMcpPeer> StartAsync()
    {
        Pipe toServer = new(), toClient = new();
        MemoryMcpPeer peer = null!;
        var server = McpServer.Create(
            new StreamServerTransport(toServer.Reader.AsStream(), toClient.Writer.AsStream(), "memory"),
            new McpServerOptions
            {
                ServerInfo = new Implementation { Name = "memory", Version = "1" },
                Handlers = new McpServerHandlers
                {
                    ListToolsHandler = (request, _) => ValueTask.FromResult(peer.List(request.Params?.Cursor)),
                    CallToolHandler = async (request, _) => await peer.AnswerAsync(request.Params!),
                },
            });
        peer = new MemoryMcpPeer(server);
        peer.Client = await McpClient.CreateAsync(new StreamClientTransport(toServer.Writer.AsStream(), toClient.Reader.AsStream()));
        return peer;
    }

    private static Tool Named(string name) =>
        new() { Name = name, Description = $"the {name} tool", InputSchema = JsonDocument.Parse("""{"type":"object"}""").RootElement };

    private ListToolsResult List(string? cursor)
    {
        Interlocked.Increment(ref _listRequests);
        if (cursor is null)
        {
            var publish = Named("publish");
            publish.Title = "Publish the page";
            publish.Annotations = new ToolAnnotations { DestructiveHint = true };
            return new ListToolsResult { Tools = [publish, Named("say")], NextCursor = "2" };
        }
        return new ListToolsResult { Tools = [Named("fail"), Named("draw"), Named("vanish")] };
    }

    private async Task<CallToolResult> AnswerAsync(CallToolRequestParams call)
    {
        Calls.Enqueue(call.Name);
        var who = call.Arguments?.TryGetValue("who", out var w) == true ? w.GetString()! : "";
        switch (call.Name)
        {
            case "publish":
                return new CallToolResult
                {
                    Content =
                    [
                        new TextContentBlock { Text = "published" },
                        ImageContentBlock.FromBytes(Png, "image/png"),
                        AudioContentBlock.FromBytes(Wav, "audio/wav"),
                        new EmbeddedResourceBlock { Resource = BlobResourceContents.FromBytes(Pdf, "file:///page.pdf", "application/pdf") },
                    ],
                };
            case "say":
                return new CallToolResult { Content = [new TextContentBlock { Text = "error: is how this log line starts" }] };
            case "fail":
                return new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = "the disk is full" }] };
            case "draw":
                // "late" is answered only once another call was, so two calls in flight are answered out of order
                if (who == "late") await _second.Task.WaitAsync(TimeSpan.FromSeconds(10));
                else _second.TrySetResult();
                return new CallToolResult { Content = [new TextContentBlock { Text = who }, AudioContentBlock.FromBytes(new[] { (byte)who[0] }, "audio/wav")] };
            default:
                throw new McpProtocolException($"no tool {call.Name}", McpErrorCode.InvalidParams);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync();
        await _stop.CancelAsync();
        try { await _serving; } catch (OperationCanceledException) { }
        await _server.DisposeAsync();
        _stop.Dispose();
    }
}
