using System.Diagnostics;
using Lyntai.Agents;
using Lyntai.Inference;
using Lyntai.Tests.Fakes;
using Lyntai.Tools.Mcp;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Lyntai.Tests.Tools;

/// <summary>What an application gets of an MCP tool beside the text its model reads: the listing it already made, and each call's
/// own result, from the one call. Against a real server over in-memory pipes.</summary>
public class McpToolsetResultTests
{
    private const string Png = "image/png";

    [Fact]
    public async Task FromTools_adapts_the_listing_the_app_already_made_without_asking_the_server_again()
    {
        await using var peer = await MemoryMcpPeer.StartAsync();
        var listed = await peer.Client.ListToolsAsync();
        Assert.Equal(2, peer.ListRequests);   // one listing, two pages

        var tools = McpToolset.FromTools(listed);

        Assert.Equal(["publish", "say", "fail", "draw", "vanish"], tools.Select(t => t.Name));
        Assert.Equal("the publish tool", tools[0].Description);
        Assert.Equal("Publish the page", listed[0].Title);
        Assert.True(listed[0].ProtocolTool.Annotations!.DestructiveHint);
        await tools[1].InvokeAsync("{}");
        Assert.Equal(2, peer.ListRequests);
        Assert.Equal(["say"], peer.Calls);
    }

    [Fact]
    public async Task A_tool_the_app_renamed_is_called_by_the_servers_own_name()
    {
        await using var peer = await MemoryMcpPeer.StartAsync();
        var seen = new List<McpToolResult>();
        var say = (await peer.Client.ListToolsAsync()).Single(t => t.Name == "say").WithName("site_say");

        var tool = Assert.Single(McpToolset.FromTools([say], new McpToolsetOptions { OnResult = seen.Add }));
        await tool.InvokeAsync("{}");

        Assert.Equal("site_say", tool.Name);
        Assert.Equal(["say"], peer.Calls);
        Assert.Same(say, Assert.Single(seen).Tool);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1024, 1)]
    [InlineData(3, 0)]   // a cap under the picture's four bytes
    public async Task OnResult_hands_the_app_every_file_of_the_one_call_and_changes_nothing_the_model_reads(long maxImageBytes, int images)
    {
        await using var peer = await MemoryMcpPeer.StartAsync();
        var listed = await peer.Client.ListToolsAsync();
        var seen = new List<McpToolResult>();
        var plain = (IAttachmentTool)McpToolset.FromTools(listed, new McpToolsetOptions { MaxImageBytes = maxImageBytes })[0];
        var watched = (IAttachmentTool)McpToolset.FromTools(listed, new McpToolsetOptions { MaxImageBytes = maxImageBytes, OnResult = seen.Add })[0];

        var before = await plain.InvokeWithAttachmentsAsync("""{"who":"a"}""");
        var observed = await watched.InvokeWithAttachmentsAsync("""{"who":"a"}""");

        Assert.Equal(before.Text, observed.Text);
        Assert.Equal(images, observed.Attachments?.Count ?? 0);
        Assert.Equal(images, before.Attachments?.Count ?? 0);
        Assert.Equal(2, peer.Calls.Count);   // one each: the files came with the watched call, not from another
        var answer = Assert.Single(seen);
        Assert.Same(listed[0], answer.Tool);
        Assert.Equal("""{"who":"a"}""", answer.ArgumentsJson);
        Assert.Equal(MemoryMcpPeer.Png, answer.Result.Content.OfType<ImageContentBlock>().Single().DecodedData.ToArray());
        Assert.Equal(MemoryMcpPeer.Wav, answer.Result.Content.OfType<AudioContentBlock>().Single().DecodedData.ToArray());
        var pdf = Assert.IsType<BlobResourceContents>(answer.Result.Content.OfType<EmbeddedResourceBlock>().Single().Resource);
        Assert.Equal(("application/pdf", "file:///page.pdf"), (pdf.MimeType, pdf.Uri));
        Assert.Equal(MemoryMcpPeer.Pdf, pdf.DecodedData.ToArray());
    }

    [Fact]
    public async Task A_real_failure_and_a_text_that_only_starts_like_one_are_told_apart()
    {
        await using var peer = await MemoryMcpPeer.StartAsync();
        var failed = new Dictionary<string, bool>();
        var tools = McpToolset.FromTools(await peer.Client.ListToolsAsync(),
            new McpToolsetOptions { OnResult = r => failed[r.Tool.Name] = r.Result.IsError == true });

        Assert.Equal("error: is how this log line starts", await tools.Single(t => t.Name == "say").InvokeAsync("{}"));
        Assert.Equal("error: the disk is full", await tools.Single(t => t.Name == "fail").InvokeAsync("{}"));

        Assert.False(failed["say"]);
        Assert.True(failed["fail"]);
    }

    [Fact]
    public async Task A_call_the_server_never_answered_hands_the_app_nothing()
    {
        await using var peer = await MemoryMcpPeer.StartAsync();
        var seen = new List<McpToolResult>();
        var tools = McpToolset.FromTools(await peer.Client.ListToolsAsync(), new McpToolsetOptions { OnResult = seen.Add });

        Assert.StartsWith("error:", await tools[0].InvokeAsync("not json"));
        await Assert.ThrowsAnyAsync<Exception>(() => tools.Single(t => t.Name == "vanish").InvokeAsync("{}"));

        Assert.Empty(seen);
        Assert.Equal(["vanish"], peer.Calls);
    }

    [Fact]
    public async Task An_OnResult_that_throws_does_not_tell_the_model_a_call_that_ran_has_failed()
    {
        await using var peer = await MemoryMcpPeer.StartAsync();
        var tools = McpToolset.FromTools(await peer.Client.ListToolsAsync(),
            new McpToolsetOptions { OnResult = _ => throw new InvalidOperationException("the window is closed") });

        using var span = new Activity("call").Start();

        Assert.StartsWith("published\n", await tools[0].InvokeAsync("{}"));

        Assert.Single(peer.Calls);
        Assert.Contains(Assert.Single(span.Events).Tags, tag => tag.Value is "the window is closed");   // dropped, and findable
    }

    [Fact]
    public async Task In_a_streamed_run_each_call_id_gets_its_own_files_and_the_model_gets_text_and_the_picture()
    {
        await using var peer = await MemoryMcpPeer.StartAsync();
        var inbox = new AsyncLocal<List<McpToolResult>?>();
        var provider = new FakeTextProvider("p") { SupportsToolCalls = true };
        provider.Replies.Enqueue(new TextResponse("", ProviderVerdict.Ok)
        {
            ToolCalls =
            [
                new TextToolCall("c1", "draw", """{"who":"a"}"""), new TextToolCall("c2", "draw", """{"who":"b"}"""),
                new TextToolCall("c3", "publish", "{}"), new TextToolCall("c4", "vanish", "{}"),
            ],
        });
        provider.Replies.Enqueue(new TextResponse("done", ProviderVerdict.Ok));
        var tools = McpToolset.FromTools(await peer.Client.ListToolsAsync(),
            new McpToolsetOptions { MaxImageBytes = 1024, OnResult = r => inbox.Value?.Add(r) });
        await using var sp = Services(provider, tools);

        var mine = new List<McpToolResult>();
        var shown = new Dictionary<string, McpToolResult?>();
        inbox.Value = mine;
        await foreach (var e in sp.GetRequiredService<IToolLoop>().StreamAsync(Ask("publish it")))
        {
            if (e is ToolCall) mine.Clear();
            if (e is ToolResult r) shown[r.CallId!] = mine.SingleOrDefault();
        }

        Assert.Equal("a", TextOf(shown["c1"]!));
        Assert.Equal("b", TextOf(shown["c2"]!));
        Assert.Equal(4, shown["c3"]!.Result.Content.Count);
        Assert.Null(shown["c4"]);   // never answered: the run's own error result is all there is
        Assert.Equal(["draw", "draw", "publish", "vanish"], peer.Calls);
        var told = provider.Calls[1].Messages;
        Assert.Equal(Png, Assert.Single(told.SelectMany(m => m.Attachments ?? [])).MediaType);   // no audio, no document
        Assert.Contains(told, m => m.Content.Contains("[resource content: file:///page.pdf, application/pdf, 2048 bytes]"));
    }

    [Theory]
    [InlineData(true)]    // each run adapts the one listing for itself
    [InlineData(false)]   // the runs share the adapted tools, told apart by the app's own AsyncLocal
    public async Task Two_runs_calling_one_tool_at_once_each_get_their_own_answer(bool perRun)
    {
        await using var peer = await MemoryMcpPeer.StartAsync();
        var listed = await peer.Client.ListToolsAsync();
        var inbox = new AsyncLocal<List<McpToolResult>?>();
        var shared = McpToolset.FromTools(listed, new McpToolsetOptions { OnResult = r => inbox.Value?.Add(r) });

        async Task<List<McpToolResult>> RunAsync(string who)
        {
            var provider = new FakeTextProvider("p");   // the prompt protocol, which has no call id
            provider.Replies.Enqueue(new TextResponse($$$"""{"tool":"draw","arguments":{"who":"{{{who}}}"}}""", ProviderVerdict.Ok));
            provider.Replies.Enqueue(new TextResponse("""{"final":"done"}""", ProviderVerdict.Ok));
            var mine = new List<McpToolResult>();
            inbox.Value = perRun ? null : mine;
            await using var sp = Services(provider, perRun ? McpToolset.FromTools(listed, new McpToolsetOptions { OnResult = mine.Add }) : shared);
            var result = await sp.GetRequiredService<IToolLoop>().RunAsync(Ask("draw"));
            Assert.StartsWith(who, Assert.Single(result.Steps).Result);
            return mine;
        }

        // "late" is answered only after "soon" was, so a last-answer-wins slot would hand each the other's
        var late = RunAsync("late");
        var soon = RunAsync("soon");

        Assert.Equal("soon", TextOf(Assert.Single(await soon)));
        Assert.Equal("late", TextOf(Assert.Single(await late)));
        Assert.Equal(2, peer.Calls.Count);
        Assert.Equal(2, peer.ListRequests);
    }

    private static string TextOf(McpToolResult answer) => answer.Result.Content.OfType<TextContentBlock>().Single().Text;

    private static TextRequest Ask(string words) => new() { Messages = [TextMessage.User(words)] };

    private static ServiceProvider Services(FakeTextProvider provider, IReadOnlyList<ITool> tools) =>
        new ServiceCollection()
            .AddLyntai(b => b.AddProvider(_ => provider).AddMcpTools(tools).UseDefaultCandidates(provider.Id))
            .BuildServiceProvider();
}
