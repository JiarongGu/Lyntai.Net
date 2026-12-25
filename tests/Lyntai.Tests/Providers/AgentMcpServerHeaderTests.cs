using Lyntai.Agents;
using Lyntai.Providers.Basic;
using Lyntai.Providers.ClaudeCli;
using Lyntai.Providers.CodexCli;

namespace Lyntai.Tests.Providers;

/// <summary>A server's own headers and its older transport: each door carries them whole or refuses the turn, and a value, which may be
/// a secret, is in no message.</summary>
public class AgentMcpServerHeaderTests
{
    private const string Secret = "s3cret";

    private static AgentMcpServer Server(params (string Name, string Value)[] headers) =>
        AgentMcpServer.Http("notes", "https://example.com/mcp") with { Headers = headers.ToDictionary(h => h.Name, h => h.Value) };

    [Fact]
    public void A_header_is_named_and_never_shown()
    {
        var shown = Server(("X-Key", Secret)).ToString();

        Assert.Contains("X-Key", shown);
        Assert.DoesNotContain(Secret, shown);
    }

    public static TheoryData<string> Unusable => ["name", "break", "twice", "token", "stdio", "url"];

    [Theory]
    [MemberData(nameof(Unusable))]
    public void A_header_that_cannot_be_sent_as_given_refuses_without_its_value(string how)
    {
        var server = how switch
        {
            "name" => Server(("X Key", Secret)),
            "break" => Server(("X-Key", Secret + "\r\nX-Other: 1")),
            "twice" => Server(("X-Key", Secret), ("x-key", Secret)),
            "token" => Server(("authorization", Secret)) with { AuthToken = Secret },
            "stdio" => AgentMcpServer.Stdio("notes", "notes") with { Headers = Server(("X-Key", Secret)).Headers },
            _ => AgentMcpServer.Sse("notes", "notes/sse"),
        };

        Assert.False(AgentMcpServers.TryValidate([server], out var refusal));
        Assert.Contains("notes", refusal);
        Assert.DoesNotContain(Secret, refusal);
    }

    [Fact]
    public void The_claude_door_writes_both()
    {
        var json = ClaudeMcpConfig.Json([Server(("X-Room", "blue")) with { AuthToken = "t" }, AgentMcpServer.Sse("old", "https://example.com/sse")]);

        Assert.Equal(
            """{"mcpServers":{"notes":{"type":"http","url":"https://example.com/mcp","headers":{"Authorization":"Bearer t","X-Room":"blue"}},"old":{"type":"sse","url":"https://example.com/sse"}}}""",
            json);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_codex_door_refuses_what_it_cannot_say(bool sse)
    {
        var server = sse ? AgentMcpServer.Sse("notes", "https://example.com/sse") : Server(("X-Key", Secret));

        Assert.True(AgentMcpServers.TryValidate([server], out _));
        Assert.False(CodexMcpConfig.TryCheck([server], out var refusal));
        Assert.DoesNotContain(Secret, refusal);
    }
}
