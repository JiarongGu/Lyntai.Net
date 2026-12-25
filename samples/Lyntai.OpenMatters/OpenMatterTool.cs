using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lyntai.Agents;
using Lyntai.Memory;

namespace Lyntai.OpenMatters;

/// <summary>Lets a model write down what the person said is unsettled. It opens and never settles: a model that thinks a matter is over
/// proposes it through the engine's own end tool (<c>AddMemoryWriteTools</c>), which the host's approver decides.</summary>
public static class OpenMatterTool
{
    /// <summary>A tool over <paramref name="book"/>.</summary>
    /// <param name="book">Where matters are kept.</param>
    /// <param name="name">The tool's name.</param>
    /// <param name="where">Whose memory the current turn writes to: the host's to say, never the model's.</param>
    public static ITool Create(MatterBook book, string name, Func<(string TaskKey, string Scope)> where) => new FunctionTool(name,
        async (arguments, ct) =>
        {
            string? text = null;
            DateTimeOffset? from = null;
            try
            {
                var stated = JsonNode.Parse(arguments) as JsonObject;
                text = (string?)stated?["matter"];
                if ((string?)stated?["from"] is { } day)
                    from = DateTimeOffset.TryParse(day, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
                        ? parsed
                        : throw new FormatException();
            }
            catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
            {
                return """{"error":"'matter' is a text and 'from' an ISO 8601 date such as 2026-03-06; nothing was written"}""";
            }
            if (string.IsNullOrWhiteSpace(text)) return """{"error":"say in 'matter' what is unsettled; nothing was written"}""";

            var (task, scope) = where();
            var open = await book.OpenAsync(new MemoryWrite(task, scope, text.Trim()), from, ct).ConfigureAwait(false);
            return new JsonObject { ["open"] = open.Text, ["from"] = open.From?.ToString("O", CultureInfo.InvariantCulture) }.ToJsonString();
        },
        "Note something the person said is not settled yet, so a later conversation can come back to it: a promise either of you made, " +
        "an answer being waited for, a quarrel not made up. How strongly they feel is not the test. A promise said flatly is one; a " +
        "strong feeling about something that is over is not. If you are not sure it is unsettled, ask them instead of noting it.",
        """
        {"type":"object","required":["matter"],"properties":{
          "matter":{"type":"string","description":"What is unsettled, in one short sentence and the person's own language."},
          "from":{"type":"string","description":"Only if they gave a time: the ISO 8601 date before which there is nothing to ask."}
        }}
        """);
}
