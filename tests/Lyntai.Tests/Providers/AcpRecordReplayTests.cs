using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Lyntai.Agents;
using Lyntai.Providers.Acp;
using Xunit.Abstractions;

namespace Lyntai.Tests.Providers;

/// <summary>
/// A host's own ACP logs read through the real <see cref="AcpAgentReader"/>, so a claim about what an agent sends is held by what
/// agents sent. Opt in with <c>LYNTAI_ACP_RECORDS</c>, a folder of <c>&lt;run&gt;/log.jsonl</c> files, one frame a line as
/// <c>{"at":"&lt;time&gt;","dir":"in"|"out","msg":&lt;JSON-RPC frame&gt;}</c> with <c>in</c> the agent's; <c>LYNTAI_ACP_RECORDS_MAX_MB</c>
/// leaves out a longer log (32 when unset). It starts no agent.
///
/// <para>A log holds a person's work: the test prints counts and run names, never a frame's content, and no log belongs in this
/// repository.</para>
/// </summary>
public class AcpRecordReplayTests(ITestOutputHelper output)
{
    private static string? Records => Environment.GetEnvironmentVariable("LYNTAI_ACP_RECORDS");

    private static long MaxBytes =>
        (long.TryParse(Environment.GetEnvironmentVariable("LYNTAI_ACP_RECORDS_MAX_MB"), out var mb) ? mb : 32) * 1_000_000;

    [SkippableTheory] // the one-turn door's reader, and the same log as the first turn of a kept run
    [InlineData(false)]
    [InlineData(true)]
    public void Every_recorded_turn_reads_as_one_whole_call_per_tool_and_the_recorded_ending(bool kept)
    {
        Skip.If(string.IsNullOrWhiteSpace(Records), "LYNTAI_ACP_RECORDS not set");
        var logs = new DirectoryInfo(Records!).EnumerateFiles("log.jsonl", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 1 })
            .ToList();
        var taken = logs.Where(f => f.Length <= MaxBytes).OrderByDescending(f => f.Length).ToList();
        Skip.If(taken.Count == 0, "LYNTAI_ACP_RECORDS holds no log.jsonl under the size bound");

        var all = new ConcurrentBag<Replay>();
        Parallel.ForEach(taken, new ParallelOptions { MaxDegreeOfParallelism = 3 }, file => all.Add(Replay.Of(file, kept)));

        var turns = all.Where(r => r.Prompted).ToList();
        var shownAfter = turns.SelectMany(r => r.ShownAfter).Order().ToList();
        output.WriteLine($"logs {logs.Count}, over the size bound {logs.Count - taken.Count}, with a prompt {turns.Count}, frames {turns.Sum(r => r.Frames)}");
        output.WriteLine($"calls {turns.Sum(r => r.Calls)}, whose arguments came after the first frame {turns.Sum(r => r.Late)}, shown without the last of them {turns.Sum(r => r.Lost.Count)}");
        output.WriteLine($"calls shown more or less than once {turns.Sum(r => r.Miscounted.Count)}, after their result {turns.Sum(r => r.Backwards.Count)}");
        if (shownAfter.Count > 0)
            output.WriteLine($"shown after the last argument: p50 {At(shownAfter, 0.5):0.000}s, p99 {At(shownAfter, 0.99):0.000}s, max {shownAfter[^1]:0.000}s");
        output.WriteLine($"never given arguments {turns.Sum(r => r.Bare)}, opened with some and stated again otherwise {turns.Sum(r => r.Restated)}");
        foreach (var call in turns.SelectMany(r => r.Lost).Take(50)) output.WriteLine($"without its last arguments: {call}");
        foreach (var kind in turns.SelectMany(r => r.Unread).GroupBy(k => k).OrderByDescending(g => g.Count()))
            output.WriteLine($"unread {kind.Key}: {kind.Count()} turns");
        foreach (var end in turns.GroupBy(r => $"{r.Stop ?? "no answer"} -> {r.Verdict ?? "no terminal"}").OrderByDescending(g => g.Count()))
            output.WriteLine($"{end.Key}: {end.Count()}");

        Assert.Empty(turns.SelectMany(r => r.Miscounted));
        Assert.Empty(turns.SelectMany(r => r.Backwards));
        Assert.Empty(turns.SelectMany(r => r.Lost));
        Assert.DoesNotContain(turns.SelectMany(r => r.Unread), k => k.EndsWith(NamesSomeone, StringComparison.Ordinal));
        Assert.All(turns.Where(r => r.Stop is not null), r => Assert.NotNull(r.Verdict));
    }

    private const string NamesSomeone = ", whose sample holds a mail address";

    private static readonly Regex Address = new(@"[\w.+-]+@[\w-]+\.\w", RegexOptions.CultureInvariant);

    private static double At(List<double> sorted, double share) => sorted[Math.Min(sorted.Count - 1, (int)(sorted.Count * share))];

    /// <summary>One log through one reader, beside what the log itself says of each call.</summary>
    private sealed class Replay
    {
        private sealed class Told
        {
            public string First = "";
            public string Last = "";
            public DateTimeOffset LastAt;
            public int Shown;
            public bool ResultShown;
            public string Has = "";
        }

        public bool Prompted { get; private set; }
        public int Frames { get; private set; }
        public int Calls { get; private set; }
        public int Late { get; private set; }
        public int Bare { get; private set; }
        public int Restated { get; private set; }
        public List<string> Lost { get; } = [];
        public List<string> Miscounted { get; } = [];
        public List<string> Backwards { get; } = [];
        public List<double> ShownAfter { get; } = [];
        public List<string> Unread { get; } = [];
        public string? Stop { get; private set; }
        public string? Verdict { get; private set; }

        public static Replay Of(FileInfo file, bool kept)
        {
            var replay = new Replay();
            replay.Run(file, kept);
            return replay;
        }

        private void Run(FileInfo file, bool kept)
        {
            var run = file.Directory!.Name;
            var outbox = Channel.CreateUnbounded<string>();
            var methods = new Dictionary<string, string>(StringComparer.Ordinal);
            var told = new Dictionary<string, Told>(StringComparer.Ordinal);
            AcpAgentReader? reader = null;
            AcpTurnState? turn = null;
            string? session = null;

            foreach (var line in File.ReadLines(file.FullName))
            {
                using var doc = Parse(line);
                if (doc is null) continue;
                var frame = doc.RootElement.GetProperty("msg");
                var method = frame.TryGetProperty("method", out var m) ? m.GetString() : null;
                var id = frame.TryGetProperty("id", out var i) ? i.GetRawText() : null;
                if (doc.RootElement.GetProperty("dir").GetString() == "out")
                {
                    if (method is null || id is null) continue;
                    methods[id] = method;
                    if (method is "session/load" or "session/resume") session = frame.GetProperty("params").GetProperty("sessionId").GetString();
                    if (method != "session/prompt") continue;
                    Prompted = true;
                    if (kept) reader?.TryPrompt("replayed", queuedWords: true, _ => null, out turn);
                    continue;
                }

                var at = doc.RootElement.GetProperty("at").GetDateTimeOffset();
                var text = frame.GetRawText();
                if (method is null && id is not null)
                {
                    // the reader numbers its own requests, so an answer is given the number its request has there
                    var asked = methods.GetValueOrDefault(id);
                    if (OwnId(asked, turn) is not { } own) continue;
                    var answered = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(text)!;
                    answered["id"] = JsonSerializer.SerializeToElement(own);
                    text = JsonSerializer.Serialize(answered);
                    if (asked == "session/prompt" && answered.TryGetValue("result", out var result) && result.TryGetProperty("stopReason", out var stop)) Stop = stop.GetString();
                }

                reader ??= Started(session, outbox, kept);
                Frames++;
                if (Prompted && method == "session/update") Hear(frame.GetProperty("params").GetProperty("update"), at, told);
                else if (Prompted && method == "session/request_permission") Hear(frame.GetProperty("params").GetProperty("toolCall"), at, told);
                See(run, kept ? [.. reader.ReadRun(text).Where(e => e.Turn is not null && e.Turn == turn).Select(e => e.Event)] : reader.Read(text), at, told);
                if (Verdict is not null) break;
            }

            if (reader is not null) Unread.AddRange((turn?.Unread.Snapshot() ?? reader.Unread()).Select(u => $"{u.Type} {u.Subtype}{(Address.IsMatch(u.Sample) ? NamesSomeone : "")}"));
            foreach (var (id, call) in told)
            {
                Calls++;
                if (call.Last.Length == 0) Bare++;
                else if (call.First != call.Last) Late++;
                // a log that ends mid-turn has no terminal, so nothing was owed a call still being written
                if (Verdict is null) continue;
                if (call.Shown != 1) Miscounted.Add($"{run} {id} x{call.Shown}");
                else if (call.Has != call.Last && call.First.Length == 0) Lost.Add($"{run} {id}");
                else if (call.Has != call.Last) Restated++;
            }
        }

        private static JsonDocument? Parse(string line)
        {
            try
            {
                return line.Length == 0 ? null : JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 512 });
            }
            catch (JsonException)
            {
                return null;   // a log cut off as its writer died
            }
        }

        private static AcpAgentReader Started(string? session, Channel<string> outbox, bool kept)
        {
            var reader = new AcpAgentReader(
                new AgentSessionOptions { Prompt = "replayed", ResumeToken = session }, ".", "0", outbox.Writer, TimeProvider.System, [], kept: kept);
            reader.Start();
            return reader;
        }

        private static int? OwnId(string? method, AcpTurnState? turn) => method switch
        {
            "initialize" => 1,
            "session/new" or "session/load" or "session/resume" => 2,
            "session/prompt" => turn?.Id ?? 3,
            _ => null,
        };

        // what the record says of a call's arguments, read apart from the reader: the last rawInput that holds anything, in an
        // update of the call or in a request about one not shown yet (a request spells the same arguments in another order)
        private static void Hear(JsonElement update, DateTimeOffset at, Dictionary<string, Told> told)
        {
            if (!update.TryGetProperty("toolCallId", out var named)) return;
            var asked = !update.TryGetProperty("sessionUpdate", out var kind);
            if (!asked && kind.GetString() is not ("tool_call" or "tool_call_update")) return;
            var first = !told.TryGetValue(named.GetString()!, out var call);
            if (asked && (first || call!.Shown > 0)) return;
            if (first) told[named.GetString()!] = call = new Told();
            if (!update.TryGetProperty("rawInput", out var input) || input.ValueKind == JsonValueKind.Null) return;
            var raw = input.GetRawText();
            if (raw == "{}" || raw == call!.Last) return;
            if (first) call.First = raw;
            call.Last = raw;
            call.LastAt = at;
        }

        private void See(string run, IReadOnlyList<AgentStreamEvent> events, DateTimeOffset at, Dictionary<string, Told> told)
        {
            foreach (var evt in events)
            {
                switch (evt)
                {
                    case ToolCall { CallId: { } id } shown when told.TryGetValue(id, out var call):
                        call.Shown++;
                        if (call.ResultShown) Backwards.Add($"{run} {id}");
                        ShownWith(shown, call, at);
                        break;
                    case ToolResult { CallId: { } id } when told.TryGetValue(id, out var call):
                        call.ResultShown = true;
                        break;
                    case SessionEnded ended:
                        Verdict = ended.Verdict.ToString();
                        break;
                }
            }
        }

        private void ShownWith(ToolCall shown, Told call, DateTimeOffset at)
        {
            using var args = JsonDocument.Parse(shown.ArgumentsJson, new JsonDocumentOptions { MaxDepth = 512 });
            if (args.RootElement.TryGetProperty("rawInput", out var input) && input.ValueKind != JsonValueKind.Null && input.GetRawText() is not "{}" and var raw)
                call.Has = raw;
            if (call.Last.Length > 0) ShownAfter.Add((at - call.LastAt).TotalSeconds);
        }
    }
}
