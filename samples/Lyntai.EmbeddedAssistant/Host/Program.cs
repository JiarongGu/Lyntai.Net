using Lyntai;
using Lyntai.Agents;
using Lyntai.EmbeddedAssistant;
using Lyntai.Storage;
using Microsoft.Extensions.DependencyInjection;

// The calendar application with its assistant, in a console. `check` plays the README's story through and fails if any of it is untrue.
Console.OutputEncoding = System.Text.Encoding.UTF8;
if (args is ["check", ..]) return await HallChecks.RunAsync(args.Length > 1 ? args[1] : AppContext.BaseDirectory);

if (args is ["check-crash", var crashing, var tool, .. var agent]) { await HallChecks.DieAsync(crashing, tool, agent is [var id] ? id : null); return 0; }   // the check runs this one itself, and it does not come back

string? Option(string name) => Array.IndexOf(args, name) is >= 0 and var at && at + 1 < args.Length ? args[at + 1] : null;
var folder = Directory.CreateDirectory(Option("--data") ?? Path.Combine(AppContext.BaseDirectory, "hall")).FullName;
var calendar = new HallCalendar(Path.Combine(folder, "calendar.json"));
TaskCompletionSource<bool>? question = null;    // what the application waits for a yes to; the next line typed answers it
var typing = true;
await using var app = HallApp.Open(folder, calendar, Ask, cfg =>
{
    _ = Option("--ollama") is { } model ? cfg.AddOllamaProvider(model: model).UseDefaultCandidates("ollama") : cfg.AddStandInModels().UseDefaultCandidates("stand-in-a");
    // whoever may take over; none is started before it is asked
    cfg.AddStandInAgent("stand-in-agent").AddClaudeCliAgentSession(id: "claude").AddAcpAgentSession("codex", command: "codex-acp");
});
var (assistant, desk) = (app.GetRequiredService<Assistant>(), app.GetRequiredService<Desk>());
var (matter, person) = ("spring-concert", "Mei");
using var closing = new CancellationTokenSource();

Console.WriteLine($"""
    Hall calendar. Data: {folder}
    /bring <title> | <text or a file>   /revise <number> | <text>   /withdraw <number> | <why>   /desk
    /calendar   /answers   /waiting   /as <name>   /model <provider id>   /quit       anything else goes to the assistant, also while it is at work
    /agent <id>   another maker's agent goes on: {string.Join(", ", app.GetRequiredService<AgentProviderRegistry>().Ids)}; /agent own gives it back
    /open   what nobody knows the end of, or is still to do   /settle <entry> | <what became of it>
    """);
Console.CancelKeyPress += (_, e) => { e.Cancel = true; _ = StopAsync(); };   // Ctrl+C stops the message at work, not the application
var working = AnswerAsync();                    // first of all: what the last process had begun, or had answered and not shown
while (true)
{
    if (Console.ReadLine() is not { } line || line == "/quit") break;
    if (Interlocked.Exchange(ref question, null) is { } asked) { asked.TrySetResult(line.Trim() is "y" or "Y"); continue; }
    if (string.IsNullOrWhiteSpace(line)) continue;
    var (command, rest) = line.StartsWith('/') && line.IndexOf(' ') is > 0 and var gap ? (line[..gap], line[(gap + 1)..].Trim()) : (line, "");
    var parts = rest.Split('|', 2, StringSplitOptions.TrimEntries);
    try
    {
        switch (command)
        {
            case "/bring" when parts.Length == 2:
                Show(await desk.BringAsync(matter, person, parts[0], File.Exists(parts[1]) ? await File.ReadAllTextAsync(parts[1]) : parts[1])); break;
            case "/revise" when parts.Length == 2 && await OnDesk(parts[0]) is { Title: not null } old:
                Show(await desk.ReviseAsync(matter, person, old, parts[1])); break;
            case "/withdraw" when await OnDesk(parts[0]) is { } gone:
                Console.WriteLine(await desk.TakeBackAsync(matter, gone, parts.Length == 2 ? parts[1] : $"withdrawn by {person}") ? "Off the desk." : "It changed meanwhile."); break;
            case "/desk": foreach (var item in await desk.CurrentAsync(matter)) Show(item); break;
            case "/calendar": foreach (var b in calendar.All) Console.WriteLine($"  {b.Day:yyyy-MM-dd} {b.Title}"); break;
            case "/answers":
                foreach (var answer in await assistant.AnswersAsync(matter)) Console.WriteLine($"{answer.Text}\n{string.Join("\n", HallApp.Lines(answer.Sources))}"); break;
            case "/waiting": foreach (var m in await assistant.WaitingAsync(matter)) Console.WriteLine($"  {m.By}: {m.Text} ({m.State})"); break;
            case "/as" when rest.Length > 0: person = rest; break;
            case "/model" when rest.Length > 0: await app.GetRequiredService<IKeyValueStore>().SetAsync("lyntai.route.assistant", rest); break;
            case "/agent" when rest.Length > 0: working = Task.WhenAll(working, HandOverAsync(rest == "own" ? null : rest)); break;
            case "/open": foreach (var e in await assistant.LeftOpenAsync(matter)) Console.WriteLine($"  [{e.Id}] {e.Text}"); break;
            case "/settle" when parts.Length == 2: await assistant.SettleAsync(matter, parts[0].Trim('[', ']'), person, parts[1]); break;
            case ['/', ..]: Console.WriteLine("Not a command here, or no such number on the desk."); break;
            default:
                await assistant.PostAsync(matter, person, line);         // kept before anything else happens to it
                working = Task.WhenAll(working, AnswerAsync());          // and answered in its turn, while the next line is typed
                break;
        }
    }
    catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or KeyNotFoundException) { Console.WriteLine(ex.Message); }
}
typing = false;
Interlocked.Exchange(ref question, null)?.TrySetResult(false);
if (!Console.IsInputRedirected) await closing.CancelAsync();             // what has no answer yet is gone on with at the next start
await working;
return 0;

// the one way in: at the start and after every message. A second call waits for the first and finds nothing left
Task AnswerAsync() => Task.Run(async () =>
{
    try
    {
        await foreach (var reply in assistant.AnswerAsync(matter, e => { if (e is ToolCall call) Console.WriteLine($"  … {call.Name} {call.ArgumentsJson}"); }, ct: closing.Token))
        {
            Console.WriteLine($"To {reply.Message.By}, \"{reply.Message.Text}\"{(reply.Agent is { } who ? $", from {who}" : "")}:\n{(reply.Problem is { } why ? $"No answer ({reply.Verdict}): {why}" : reply.Text)}");
            foreach (var source in HallApp.Lines(reply.Sources)) Console.WriteLine(source);
            if (reply.Problem is not null && reply.Done.Count > 0) Console.WriteLine($"  already done: {string.Join("; ", reply.Done)}");
        }
    }
    catch (OperationCanceledException) { }                               // closing
    catch (Exception ex) { Console.WriteLine($"The messages are kept, and could not be answered now: {ex.Message}"); }
});

// whoever is at work finishes the step it is in, which may be a question to you, so the next line is read meanwhile
Task HandOverAsync(string? agent) => Task.Run(async () =>
{
    try { await assistant.HandOverAsync(matter, agent, person, closing.Token); }
    catch (OperationCanceledException) { return; }
    catch (Exception ex) { Console.WriteLine(ex.Message); return; }
    Console.WriteLine($"{agent ?? "Your own model"} goes on from here.");
    await AnswerAsync();
});

async Task StopAsync()
{
    if ((await assistant.WaitingAsync(matter)).FirstOrDefault() is { } now) await assistant.StopAsync(matter, now.Id, person);
}

async Task<bool> Ask(string words, CancellationToken ct)
{
    if (!typing) return false;
    var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    Interlocked.Exchange(ref question, answer);
    Console.WriteLine($"  ? {words} [y/N]");
    try { return await answer.Task.WaitAsync(ct); }
    finally { Interlocked.CompareExchange(ref question, null, answer); }
}

async Task<DeskItem?> OnDesk(string number) => (await desk.CurrentAsync(matter)).FirstOrDefault(i => i.Id == number.Trim('[', ']'));
static void Show(DeskItem? item) => Console.WriteLine(item is null ? "It changed meanwhile." : $"  [{item.Id}] {item.Title ?? item.By + " said"}: {item.Text}");
