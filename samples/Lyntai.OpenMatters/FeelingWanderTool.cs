using System.Text.Json;
using System.Text.Json.Nodes;
using Lyntai.Agents;
using Lyntai.Memory;

namespace Lyntai.OpenMatters;

/// <summary>Lets a model look back on a topic by itself. The engine's own memory tools print an entry's words and none of its metadata, so
/// through them a model is not told when a moment was; this answers with <see cref="FeelingWander.Render"/>'s dated lines.</summary>
public static class FeelingWanderTool
{
    /// <summary>A tool over <paramref name="feelings"/>. It reads and changes nothing.</summary>
    /// <param name="feelings">Where the moments are kept.</param>
    /// <param name="name">The tool's name.</param>
    /// <param name="where">Whose memory the current turn reads: the host's to say, never the model's.</param>
    /// <param name="maxItems">The most moments one call returns.</param>
    public static ITool Create(FeelingWander feelings, string name, Func<(string TaskKey, string Scope)> where, int maxItems) => new FunctionTool(name,
        async (arguments, ct) =>
        {
            string? topic = null;
            try { topic = (string?)(JsonNode.Parse(arguments) as JsonObject)?["topic"]; }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }   // no topic, said below
            if (string.IsNullOrWhiteSpace(topic)) return """{"error":"say in 'topic', as a text, what to look back on"}""";

            var (task, scope) = where();
            var moments = await feelings.AboutAsync(new MemoryQuery(task, scope, topic.Trim()), maxItems, ct).ConfigureAwait(false);
            return moments.Count == 0 ? """{"found":"nothing kept is about this"}""" : FeelingWander.Render(moments);
        },
        "Look back on how something was for the person and how that changed: what they said about it, each with its day, oldest first. " +
        "It is what they said then. It does not say how they feel now.",
        """
        {"type":"object","required":["topic"],"properties":{
          "topic":{"type":"string","description":"What to look back on, in a word or two the person would have used."}
        }}
        """);
}
