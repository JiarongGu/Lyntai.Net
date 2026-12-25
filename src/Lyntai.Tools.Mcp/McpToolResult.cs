using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Lyntai.Tools.Mcp;

/// <summary>One answered call of an MCP tool, as <see cref="McpToolsetOptions.OnResult"/> hands it to the app. It carries its own
/// tool and arguments, so two calls of one tool at once are never each other's.</summary>
/// <param name="Tool">The listed tool that was called, with its title and annotations.</param>
/// <param name="ArgumentsJson">The arguments it ran with, after any guard rewrite.</param>
/// <param name="Result">What the server answered, untouched. <c>IsError == true</c> is a call that failed; a text that merely
/// starts with <c>error:</c> is not.</param>
public sealed record McpToolResult(McpClientTool Tool, string ArgumentsJson, CallToolResult Result);
