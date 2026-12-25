using System.Globalization;
using Lyntai.Agents;
using Lyntai.Providers.ClaudeCli;

namespace Lyntai.EmbeddedAssistant;

/// <summary>Everything this application writes to have an assistant: who it is, what it may call, and what a person is asked first.</summary>
public static class HallAssistant
{
    /// <param name="builder">The Lyntai builder.</param>
    /// <param name="calendar">The application's own object, the one its screens use.</param>
    /// <param name="ask">Puts a question to the person and answers yes or no: a dialog, a prompt, a push message.</param>
    /// <param name="folder">The application's data folder; an agent is started in an empty one inside it.</param>
    public static LyntaiBuilder AddHallAssistant(this LyntaiBuilder builder, HallCalendar calendar, Func<string, CancellationToken, Task<bool>> ask, string folder) => builder
        .AddEmbeddedAssistant(new AssistantOptions
        {
            Role = "You help the volunteers of a village hall plan its evenings, inside their calendar application.",
            AgentTurn = id =>
            {
                var empty = Directory.CreateDirectory(Path.Combine(folder, "agent")).FullName;
                // claude asks nobody when it runs like this, so it is told beforehand that it may call ours; AskFirst still stands before each
                return id == "claude" ? new ClaudeAgentOptions { Prompt = "", WorkingDirectory = empty, AllowedTools = ["mcp__lyntai__*"], StrictMcpConfig = true, SettingSources = [] }
                    : new AgentSessionOptions { Prompt = "", WorkingDirectory = empty };
            },
        })
        .AddTool(_ => new FunctionTool("calendar_list",
            (_, _) => Task.FromResult(string.Join("\n", calendar.All.Select(b => $"{b.Day:yyyy-MM-dd} booking {b.Id}: {b.Title}").DefaultIfEmpty("No evening is booked."))),
            "Every evening that is booked. An evening not listed is free."))
        .AddTool(_ => new RecoverableFunctionTool("calendar_book",
            (call, _) => Task.FromResult($"Booked as {calendar.Book(Day(call.ArgumentsJson!), DeskTools.Read(call.ArgumentsJson!, "title")).Id}."),
            // cut off half way, the calendar itself says whether it is booked: an evening holds one booking
            (call, _) => Task.FromResult(call.ArgumentsJson is not { } args ? ToolCallFate.Unknown
                : calendar.All.FirstOrDefault(b => b.Day == Day(args) && b.Title == DeskTools.Read(args, "title")) is { } made ? ToolCallFate.Done($"Booked as {made.Id}.") : ToolCallFate.NotDone),
            "Book one evening.",
            """{"type":"object","required":["day","title"],"properties":{"day":{"type":"string","description":"yyyy-MM-dd"},"title":{"type":"string"}}}"""))
        .AddTool(_ => new FunctionTool("calendar_cancel",
            (args, _) => Task.FromResult($"Cancelled \"{calendar.Cancel(Id(args)).Title}\"."),
            "Cancel one booking.",
            """{"type":"object","required":["id"],"properties":{"id":{"type":"integer","description":"The booking's number, from calendar_list."}}}"""))
        .AddToolApprover(_ => new AskFirst(calendar, ask));

    private static DateOnly Day(string args) => DateOnly.ParseExact(DeskTools.Read(args, "day"), "yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static int Id(string args) => int.Parse(DeskTools.Read(args, "id"), CultureInfo.InvariantCulture);

    /// <summary>What reads runs; everything else asks, a tool added later included.</summary>
    private sealed class AskFirst(HallCalendar calendar, Func<string, CancellationToken, Task<bool>> ask) : IToolApprover
    {
        public async Task<ToolApprovalResult> ApproveAsync(ToolApprovalRequest call, CancellationToken ct = default)
        {
            string question;
            try
            {
                switch (call.ToolName)
                {
                    case "calendar_list" or DeskTools.Find: return ToolApprovalResult.Approve;
                    case "calendar_book": question = $"Book {Day(call.ArgumentsJson):dddd d MMMM yyyy} for \"{DeskTools.Read(call.ArgumentsJson, "title")}\"?"; break;
                    case "calendar_cancel":
                        var id = Id(call.ArgumentsJson);
                        question = calendar.All.FirstOrDefault(b => b.Id == id) is { } b ? $"Cancel \"{b.Title}\" on {b.Day:dddd d MMMM yyyy}?" : throw new ArgumentException($"There is no booking {id}.");
                        break;
                    case DeskTools.TakenBack: question = DeskTools.QuestionFor(call.ArgumentsJson); break;
                    default: question = $"Run {call.ToolName} with {call.ArgumentsJson}?"; break;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { return ToolApprovalResult.Deny(ex.Message); }   // nothing sensible to ask

            return await DeskTools.AskAsync(call, question, ask, ct).ConfigureAwait(false);
        }
    }
}
