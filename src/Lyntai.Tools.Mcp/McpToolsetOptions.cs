namespace Lyntai.Tools.Mcp;

/// <summary>How <see cref="McpToolset.FromClientAsync(ModelContextProtocol.Client.McpClient, McpToolsetOptions, CancellationToken)"/>
/// and <see cref="McpToolset.FromTools"/> adapt a server's tools. The defaults are today's: every result reaches the model as text.</summary>
public sealed class McpToolsetOptions
{
    /// <summary>The largest image, in decoded bytes, handed to the model beside the observation; <c>0</c>, the
    /// default, hands none. Opting in sends each image block at or under it as an attachment, which a
    /// vision-capable provider shows the model and a text-only one drops. The line naming the block stays in the
    /// text either way, and an image over the cap, or one whose data does not decode, is that line alone. Audio
    /// and blobs are always lines. Every image is billed as input on each later turn of the run.</summary>
    public long MaxImageBytes { get; set; }

    /// <summary>Hands the app what the server answered, whole, from the same call the model reads: the real
    /// <c>IsError</c>, and every image, clip and file, whatever <see cref="MaxImageBytes"/> let the model see. Null, the
    /// default, hands nothing. It changes nothing the model reads, and nothing is stored: a file lives as long as the app keeps it.
    /// <para>Called once per answer, before the model sees it, on the call's own async flow, and from several calls at
    /// once where calls run at once. Arguments that were not a JSON object, a protocol error, a timeout and a call a guard or an
    /// approver stopped have no answer, so it is not called. It is called before a guard reads the result, so a guard that
    /// withholds the text from the model has not withheld it here.</para>
    /// <para>Keep it short and let it not throw. The tool has already run, so a throw is recorded on the current
    /// activity and dropped rather than reported to the model as a failed call.</para></summary>
    public Action<McpToolResult>? OnResult { get; set; }
}
