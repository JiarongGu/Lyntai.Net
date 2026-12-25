using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Lyntai.Processes;

namespace Lyntai.Tests.Fakes;

/// <summary>An agent of the Agent Client Protocol with settings of its own: it holds a mode, a model and an effort, answers the handshake
/// and every set from them, and says the rest when a test says so. No model, no process. It serves a one-turn session and a kept run.</summary>
internal sealed class AcpPeer : IProcessRunner
{
    public const string Session = "s1";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    private readonly Channel<string> _out = Channel.CreateUnbounded<string>();
    private readonly List<JsonNode> _written = [];
    private int _spawns;

    public string Mode { get; set; } = "build";
    public string Model { get; set; } = "sky";
    public string Effort { get; set; } = "low";

    /// <summary>The settings each prompt was answered under, as <c>mode/model/effort</c>: what really ran.</summary>
    public List<string> Ran { get; } = [];

    public JsonObject Capabilities { get; set; } = [];

    public int ProtocolVersion { get; set; } = 1;

    /// <summary>The list of modes beside the options, as an agent of <c>session/set_mode</c> states it; null states none.</summary>
    public Func<AcpPeer, JsonObject?> Modes { get; set; } = _ => null;

    public Func<AcpPeer, JsonArray> Options { get; set; } = peer => [peer.ModeOption(), peer.ModelOption(), peer.EffortOption()];

    /// <summary>What a set does to the agent, before it is answered: the setting's name and the value asked.</summary>
    public Action<AcpPeer, string, string> Take { get; set; } = (peer, what, value) => peer.Set(what, value);

    /// <summary>Whether the answer to <c>session/set_config_option</c> lists the options, as the protocol has it.</summary>
    public bool AnswersWithOptions { get; set; } = true;

    /// <summary>What the agent does with a prompt; the default says nothing until the test does.</summary>
    public Action<AcpPeer, JsonNode> OnPrompt { get; set; } = (_, _) => { };

    /// <summary>Lines said just before the open is answered with its settings made, and before any prompt.</summary>
    public Action<AcpPeer>? OnOpened { get; set; }

    public bool CanPauseInactivity => true;

    /// <summary>How this runner's machine spells a directory; null = this machine's own way.</summary>
    public Func<string?, string>? Resolves { get; set; }

    public string ResolveWorkingDirectory(string? requested) =>
        Resolves is { } resolve ? resolve(requested) : Path.GetFullPath(requested ?? Directory.GetCurrentDirectory());

    /// <summary>Whether the process was killed rather than left to go.</summary>
    public bool Killed { get; private set; }

    /// <summary>Whether the agent leaves when its stdin closes; a hung one does not.</summary>
    public bool Leaves { get; set; } = true;

    public string? WorkingDirectory { get; private set; }

    public int Spawns => Volatile.Read(ref _spawns);

    public List<JsonNode> Written
    {
        get
        {
            lock (_written) return [.. _written];
        }
    }

    public IEnumerable<string> Methods => Written.Select(f => f["method"]?.GetValue<string>()).OfType<string>();

    /// <summary>The settings asked for, in the order they were sent, as <c>name=value</c>.</summary>
    public IEnumerable<string> Sets => Written.Select(f => f["method"]?.GetValue<string>() switch
    {
        "session/set_mode" => $"set_mode={f["params"]!["modeId"]}",
        "session/set_config_option" => $"{f["params"]!["configId"]}={f["params"]!["value"]}",
        _ => null,
    }).OfType<string>();

    public static JsonObject Select(string id, string? category, string current, params string[] values)
    {
        var option = new JsonObject
        {
            ["id"] = id, ["name"] = id, ["type"] = "select", ["currentValue"] = current,
            ["options"] = new JsonArray([.. values.Select(v => (JsonNode)new JsonObject { ["value"] = v, ["name"] = v })]),
        };
        if (category is not null) option["category"] = category;
        return option;
    }

    public JsonObject ModeOption() => Select("mode", "mode", Mode, "build", "careful");

    public JsonObject ModelOption() => Select("model", "model", Model, "sky", "sea");

    public JsonObject EffortOption() => Select("effort", "thought_level", Effort, "low", "high");

    public JsonObject ModeList() => new()
    {
        ["currentModeId"] = Mode,
        ["availableModes"] = new JsonArray(new JsonObject { ["id"] = "build", ["name"] = "Build" }, new JsonObject { ["id"] = "careful", ["name"] = "Careful" }),
    };

    public void Set(string what, string value)
    {
        if (what == "mode") Mode = value;
        else if (what == "model") Model = value;
        else Effort = value;
    }

    // ── what the agent says ──────────────────────────────────────────────────

    public void Say(params string[] lines)
    {
        foreach (var line in lines) _out.Writer.TryWrite(line);
    }

    /// <summary>The process ends, whatever is still open.</summary>
    public void Exit() => _out.Writer.TryComplete();

    public void Update(JsonObject update, string session = Session) => Say(new JsonObject
    {
        ["jsonrpc"] = "2.0", ["method"] = "session/update", ["params"] = new JsonObject { ["sessionId"] = session, ["update"] = update },
    }.ToJsonString());

    public void Words(string text) =>
        Update(new JsonObject { ["sessionUpdate"] = "agent_message_chunk", ["content"] = new JsonObject { ["type"] = "text", ["text"] = text } });

    public void OptionsChanged() => Update(new JsonObject { ["sessionUpdate"] = "config_option_update", ["configOptions"] = Options(this) });

    public void Reply(JsonNode frame, JsonObject result) =>
        Say(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = frame["id"]!.DeepClone(), ["result"] = result }.ToJsonString());

    public void EndTurn(string stop = "end_turn") => Reply(Written.Last(f => f["method"]?.GetValue<string>() == "session/prompt"), new JsonObject { ["stopReason"] = stop });

    /// <summary>Ask for leave. The options default to a single leave and a single refusal.</summary>
    public void Ask(string id, string call = "c1", string? session = Session, params string[] kinds)
    {
        if (kinds.Length == 0) kinds = ["allow_once", "reject_once"];
        var parameters = new JsonObject
        {
            ["toolCall"] = new JsonObject { ["toolCallId"] = call, ["title"] = "del drafts", ["kind"] = "execute" },
            ["options"] = new JsonArray([.. kinds.Select(k => (JsonNode)new JsonObject { ["optionId"] = k, ["name"] = k, ["kind"] = k })]),
        };
        if (session is not null) parameters["sessionId"] = session;
        Say(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = "session/request_permission", ["params"] = parameters }.ToJsonString());
    }

    /// <summary>What the client answered the request, once it did: the option's id, or <c>cancelled</c>.</summary>
    public async Task<string> Answered(string id)
    {
        var frame = await Wrote(f => f["method"] is null && f["id"]?.ToString() == id);
        var outcome = frame["result"]!["outcome"]!;
        return outcome["optionId"]?.ToString() ?? outcome["outcome"]!.ToString();
    }

    public async Task<JsonNode> Wrote(Func<JsonNode, bool> match)
    {
        var until = DateTime.UtcNow + Wait;
        while (true)
        {
            if (Written.FirstOrDefault(match) is { } found) return found;
            Assert.True(DateTime.UtcNow < until, "the client never wrote the frame");
            await Task.Delay(5);
        }
    }

    // ── what it does with a frame ────────────────────────────────────────────

    private void Read(JsonNode frame)
    {
        switch (frame["method"]?.GetValue<string>())
        {
            case "initialize":
                Reply(frame, new JsonObject { ["protocolVersion"] = ProtocolVersion, ["agentCapabilities"] = Capabilities.DeepClone() });
                break;
            case "session/new":
                var opened = new JsonObject { ["sessionId"] = Session };
                if (Modes(this) is { } modes) opened["modes"] = modes;
                if (Options(this) is { Count: > 0 } options) opened["configOptions"] = options;
                Reply(frame, opened);
                OnOpened?.Invoke(this);
                break;
            case "session/set_mode":
                Take(this, "mode", frame["params"]!["modeId"]!.GetValue<string>());
                Reply(frame, []);
                break;
            case "session/set_config_option":
                var id = frame["params"]!["configId"]!.GetValue<string>();
                Take(this, id, frame["params"]!["value"]!.GetValue<string>());
                Reply(frame, AnswersWithOptions ? new JsonObject { ["configOptions"] = Options(this) } : []);
                break;
            case "session/prompt":
                Ran.Add($"{Mode}/{Model}/{Effort}");
                OnPrompt(this, frame);
                break;
        }
    }

    // ── the runner ───────────────────────────────────────────────────────────

    public IAsyncEnumerable<string> ExchangeLinesAsync(string command, IReadOnlyList<string> args, IAsyncEnumerable<string> stdinLines,
        TimeSpan? inactivityTimeout = null, TimeSpan? maxDuration = null, string? workingDirectory = null,
        IReadOnlyDictionary<string, string?>? environment = null, CancellationToken ct = default) => Exchange(stdinLines, workingDirectory, ct);

    public IAsyncEnumerable<string> ExchangeLinesAsync(string command, IReadOnlyList<string> args, IAsyncEnumerable<string> stdinLines,
        InactivityPause pause, TimeSpan? inactivityTimeout = null, TimeSpan? maxDuration = null, string? workingDirectory = null,
        IReadOnlyDictionary<string, string?>? environment = null, CancellationToken ct = default) => Exchange(stdinLines, workingDirectory, ct);

    private async IAsyncEnumerable<string> Exchange(
        IAsyncEnumerable<string> stdinLines, string? workingDirectory, [EnumeratorCancellation] CancellationToken ct)
    {
        Interlocked.Increment(ref _spawns);
        WorkingDirectory = workingDirectory;
        _ = Task.Run(async () =>
        {
            await foreach (var line in stdinLines)
            {
                var frame = JsonNode.Parse(line)!;
                lock (_written) _written.Add(frame);
                Read(frame);
            }

            if (Leaves) _out.Writer.TryComplete();   // its stdin closed, so it goes
        });
        try
        {
            await foreach (var line in _out.Reader.ReadAllAsync(ct)) yield return line;
        }
        finally
        {
            Killed = ct.IsCancellationRequested;
        }
    }

    public Task<ProcessResult> RunAsync(string command, IReadOnlyList<string> args, string? stdin = null, TimeSpan? inactivityTimeout = null,
        TimeSpan? maxDuration = null, string? workingDirectory = null, IReadOnlyDictionary<string, string?>? environment = null,
        CancellationToken ct = default) => throw new NotSupportedException();

    public IAsyncEnumerable<string> StreamLinesAsync(string command, IReadOnlyList<string> args, string? stdin = null,
        TimeSpan? inactivityTimeout = null, TimeSpan? maxDuration = null, string? workingDirectory = null,
        IReadOnlyDictionary<string, string?>? environment = null, CancellationToken ct = default) => throw new NotSupportedException();
}
