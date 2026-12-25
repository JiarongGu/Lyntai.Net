using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Lyntai.Agents;
using Lyntai.Inference;
using Lyntai.Processes;
using Lyntai.Providers.Basic;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lyntai.Providers.Acp;

/// <summary>One ACP turn, as a client: feed it each line the agent writes with <see cref="Read"/> and it yields
/// the events, writing the client's next frames to the outbox as it goes — <c>initialize</c>, then
/// <c>session/new</c>, <c>session/load</c> or <c>session/resume</c>, then the sets of the mode, the model and the effort the turn
/// asks for, then <c>session/prompt</c>. Tolerant: JSON of an unexpected shape yields nothing, a line that is no message is an
/// <see cref="UnreadLine"/>, and neither throws.
/// <para><b>The mapping.</b> <c>agent_message_chunk</c> is <see cref="TextDelta"/>, <c>agent_thought_chunk</c>
/// <see cref="Thinking"/>, <c>plan</c> <see cref="PlanUpdated"/>, <c>tool_call</c> a <see cref="ToolCall"/> and a
/// <c>tool_call_update</c> that has finished a <see cref="ToolResult"/>, both carrying the update's own object. A call the
/// agent opens before its arguments is one <see cref="ToolCall"/> still, once they are whole (<see cref="AcpHeldCalls"/>).
/// The prompt's <c>usage</c> is <see cref="UsageFinal"/> and <see cref="UsageReading"/>; its <c>stopReason</c> and
/// any error end the turn. A <c>usage_update</c> is a <see cref="ContextReading"/> and, for its cost, a <see cref="SessionCost"/>;
/// a mode or config update that moved a setting is an <see cref="AgentSettingsChanged"/>. Everything else — a user message chunk,
/// the commands update, a rate-limit meta an extension reads — is no event, and nothing is inferred.</para>
/// <para><b>A load replays the conversation as updates before it answers</b>; they are dropped, so a turn's events
/// are the prompt's alone.</para></summary>
internal sealed class AcpAgentReader
{
    private const int InitializeId = 1;
    private const int OpenId = 2;
    private const int PromptId = 3;
    private const int SetModelId = 4;
    private const int SetModeId = 5;
    private const int SetEffortId = 6;
    private const int SetModelAgainId = 7;
    private const int MaxOfferedNamed = 25;

    // the parser's own default (64) refuses a deep rawInput, and a request on that line then goes unanswered
    private static readonly JsonDocumentOptions LineOptions = new() { MaxDepth = 512 };

    // a kept run's prompts count from here, so no id of the handshake's own can be read as one
    private const int KeptPromptBase = 100;

    // and a run's steers from here, so no prompt's id reaches one
    private const int SteerBase = 1 << 30;

    // and the host's own requests from here
    private const int ExtensionBase = SteerBase + (1 << 29);

    private enum Phase { Initializing, Opening, Configuring, Prompting, Kept, Done }

    private readonly AgentSessionOptions _options;
    private readonly string _cwd;
    private readonly string _clientVersion;
    private readonly ChannelWriter<string> _outbox;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly bool _kept;
    private readonly Func<AcpTurnState, object?>? _wokenSink;
    private readonly Action? _wokenMoved;
    private readonly AcpTurnState _single = new();
    private readonly AcpTurnState _idle = new();
    private readonly List<AcpTurnState> _outstanding = [];
    // what was seen while no turn ran and the next one begins with: each task event, and the latest settings and cost
    private readonly List<AgentStreamEvent> _pending = [];
    private readonly HashSet<string> _tasksStarted = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _tasksEnded = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _taskCalls = new(StringComparer.Ordinal);
    private readonly HashSet<(string Task, string Path)> _taskOutputs = [];
    private readonly bool _childSessions;
    // each announced child's own words, calls and unread frames, so none of them is the turn's
    private readonly Dictionary<string, AcpTurnState> _children = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _childEnds = new(StringComparer.Ordinal);
    // each steer sent and not yet answered, with the turn it was sent into (null: none ran)
    private readonly Dictionary<int, (TaskCompletionSource<AgentSteerResult> Answer, AcpTurnState? Into)> _steers = [];
    private int _nextSteer = SteerBase;
    // each request of the host's own that waits for its answer
    private readonly Dictionary<int, (AcpExtensionRequest Request, TaskCompletionSource<AcpExtensionReply> Answer)> _asks = [];
    private readonly Action<AgentStreamEvent>? _betweenTurns;
    private int _nextAsk = ExtensionBase;
    private JsonElement? _initializeResult;
    private JsonElement? _openResult;
    private bool _steeringOffered;
    private AcpTurnState _current;
    private AcpTurnState? _frameTurn;
    private AcpTurnState? _woken;
    private int _nextPrompt = KeptPromptBase;
    private int _wokenSeq;
    private bool _systemPending;
    private Phase _phase = Phase.Initializing;
    private string? _sessionId;
    private bool _cancelSent;
    private readonly IReadOnlyList<IAcpExtensionReader> _readers;
    private AcpExtensionSet _extensions;
    private AcpSettings _settings = AcpSettings.None;
    private AcpSettings _opened = AcpSettings.None;
    // the settings the turn asks for and has not been given yet, and the one that is out
    private readonly Queue<(string Category, string Wanted)> _wanted = new();
    private (int Id, string Category, string Wanted, string? Before, bool Listed) _asked;
    private string? _saidSinceAsked;
    private bool _modelAsked;
    // whether the settings held here are known to be from after the last set; an agent need not say what else a set moved
    private bool _settingsCurrent = true;
    private bool _imagesOffered;
    // the calls of the turns a stop ended: a request for one that comes late is not a new question
    private readonly HashSet<string> _stoppedCalls = new(StringComparer.Ordinal);
    private readonly bool _listedModelsOnly;
    private readonly string? _sessionMeta;
    private readonly IAcpPermissionApprover? _approver;
    private readonly InactivityPause? _pause;
    private readonly TimeSpan _permissionWindow;
    private readonly ILogger _logger;
    private readonly List<HeldPermission> _held = [];
    private int _frames;
    private string _line = "";
    private int _promptFrame = -1;
    private volatile bool _promptAnswered;

    /// <param name="options">The turn.</param>
    /// <param name="cwd">The absolute working directory the session opens in.</param>
    /// <param name="clientVersion">What the client says its version is.</param>
    /// <param name="outbox">Where the client's frames go, one per line.</param>
    /// <param name="time">The clock a usage reading is stamped from and a sentence's time is read against.</param>
    /// <param name="extensions">The readers of the agent's own extensions.</param>
    /// <param name="approver">Who answers a write turn's permission requests; null = the tool policy does.</param>
    /// <param name="inactivity">The turn's inactivity window: half of it is what the approver has to answer, the
    /// rest is the agent's to act on a refusal before the runner's clock ends the process.</param>
    /// <param name="logger">Diagnostics; null = none.</param>
    /// <param name="pause">Given when the wait is the approver's: a request waits as long as the approver holds it, and the
    /// runner's inactivity window is paused for as long as any request is held. Null = half the window, then a refusal.</param>
    /// <param name="kept">True for a run kept across turns: the open ends idle instead of prompting, <see cref="TryPrompt"/> sends
    /// each prompt, and a prompt's answer ends that turn and nothing else. <see cref="ReadRun"/> reads, never <see cref="Read"/>.</param>
    /// <param name="wokenSink">Kept only: builds what receives a woken turn's events, called as the turn begins.</param>
    /// <param name="wokenMoved">Kept only: told, off the lock, when a held request is answered, since the woken turn's quiet then
    /// counts again and no frame says so.</param>
    /// <param name="childSessions">Declare AIR's <c>nativeSubagentSessions</c> and read a child agent as a session of its own
    /// (<see cref="AcpChildSessions"/>).</param>
    /// <param name="listedModelsOnly">Refuse a model the agent does not list, asking nothing of it; false leaves an unlisted id to the agent.</param>
    /// <param name="sessionMeta">The host's own <c>_meta</c> of the open, as JSON; null = none.</param>
    /// <param name="betweenTurns">Kept only: told, under the lock and in the wire's order, what a reader made of a notification while no
    /// turn ran, and a reply that came then.</param>
    public AcpAgentReader(
        AgentSessionOptions options, string cwd, string clientVersion, ChannelWriter<string> outbox, TimeProvider time,
        IReadOnlyList<IAcpExtensionReader> extensions, IAcpPermissionApprover? approver = null,
        TimeSpan inactivity = default, ILogger? logger = null, InactivityPause? pause = null,
        bool kept = false, Func<AcpTurnState, object?>? wokenSink = null, Action? wokenMoved = null, bool childSessions = false,
        bool listedModelsOnly = false, string? sessionMeta = null, Action<AgentStreamEvent>? betweenTurns = null)
    {
        _kept = kept;
        _betweenTurns = betweenTurns;
        _listedModelsOnly = listedModelsOnly;
        _sessionMeta = sessionMeta;
        _childSessions = childSessions;
        _wokenSink = wokenSink;
        _wokenMoved = wokenMoved;
        _current = kept ? _idle : _single;
        _systemPending = kept && !string.IsNullOrEmpty(options.SystemPrompt) && !AgentResumeToken.HoldsSystemPrompt(options);
        _approver = approver;
        _pause = pause;
        // no window to halve (a host that configured none, or a reader built without one): the request waits on the approver alone
        _permissionWindow = pause is null && inactivity > TimeSpan.Zero && inactivity < TimeSpan.FromMilliseconds(uint.MaxValue - 1) ? inactivity / 2 : Timeout.InfiniteTimeSpan;
        _logger = logger ?? NullLogger.Instance;
        _options = options;
        _cwd = cwd;
        _clientVersion = clientVersion;
        _outbox = outbox;
        _time = time;
        _readers = extensions;
        _extensions = new AcpExtensionSet(extensions, time);
    }

    /// <summary>The place of the prompt's frame among the frames the client has queued (0 is <c>initialize</c>); -1 until
    /// it is queued. A writer that has asked for the frame after it has written it.</summary>
    public int PromptFrame => Volatile.Read(ref _promptFrame);

    /// <summary>Whether the agent has answered <c>session/prompt</c>, with a result or an error: it read the prompt.</summary>
    public bool PromptAnswered => _promptAnswered;

    /// <summary>Queue <c>initialize</c>, the first frame.</summary>
    public void Start() => Send(AcpFrames.Initialize(InitializeId, _clientVersion, asyncTasks: _kept, childSessions: _childSessions));

    /// <summary>Ask the agent to stop the running turn with <c>session/cancel</c>. False when no prompt is in
    /// flight, which leaves nothing to cancel but the process.</summary>
    public bool TryCancel()
    {
        lock (_gate)
        {
            if (_phase != Phase.Prompting || _cancelSent || _sessionId is null) return false;
            _cancelSent = true;
            Send(AcpFrames.Cancel(_sessionId));
            ReleaseHeld(answerCancelled: true);   // the protocol: a cancelled turn answers each pending request cancelled
            return true;
        }
    }

    /// <summary>The frames no case here took: a request that is not a permission request, a notification that is not a
    /// session update, and an update of a kind with no case.</summary>
    public IReadOnlyList<AgentUnreadFrame> Unread() => _single.Unread.Snapshot();

    /// <summary>The calls the turn still holds back, for a process that went before the agent could end it: each may have begun, so a
    /// caller shows them before its own terminal. Null = the one turn of a reader that is not kept.</summary>
    public IReadOnlyList<AgentStreamEvent> TakeHeld(AcpTurnState? turn = null)
    {
        lock (_gate) return HeldIn(turn ?? _single);
    }

    private List<AgentStreamEvent> HeldIn(AcpTurnState turn)
    {
        List<AgentStreamEvent> held = [.. turn.Held.TakeAll()];
        foreach (var child in _children.Keys) ShowChildsHeld(child, held);
        return held;
    }

    // null for a line that is no message at all; a message is an object, whatever it says
    private static JsonDocument? Parse(string line)
    {
        try
        {
            var doc = JsonDocument.Parse(line, LineOptions);
            if (doc.RootElement.ValueKind == JsonValueKind.Object) return doc;
            doc.Dispose();
        }
        catch (JsonException)
        {
            // printed by the agent, or by something it loaded
        }
        return null;
    }

    /// <summary>One line the agent wrote, as 0..N events.</summary>
    public IReadOnlyList<AgentStreamEvent> Read(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return [];
        _line = line;
        using var doc = Parse(line);
        if (doc is null)
        {
            lock (_gate) return _phase == Phase.Done ? [] : [new UnreadLine(line)];
        }

        try
        {
            var events = new List<AgentStreamEvent>();
            lock (_gate) ReadFrame(doc.RootElement, events);
            return events;
        }
        catch (Exception ex) when (WireJson.IsShapeFault(ex))
        {
            return [];
        }
    }

    /// <summary>One line the agent wrote to a kept run, as 0..N events each with the turn it belongs to. A null turn is the run's
    /// own: the open's events and its terminal. A frame no turn owns is dropped, but a task's start or end, and the latest settings
    /// and cost, wait for the next turn to begin, since a host reading turns would otherwise never see them.</summary>
    public IReadOnlyList<(AcpTurnState? Turn, AgentStreamEvent Event)> ReadRun(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return [];
        _line = line;
        using var doc = Parse(line);
        if (doc is null)
        {
            lock (_gate)
            {
                var speaking = _outstanding.Count > 0 ? _outstanding[0] : _woken;
                return _phase == Phase.Done || speaking is null && _phase == Phase.Kept ? [] : [(speaking, new UnreadLine(line))];
            }
        }

        try
        {
            var events = new List<AgentStreamEvent>();
            lock (_gate)
            {
                var open = _phase == Phase.Kept;
                _frameTurn = null;
                // a request or a notification no case takes is noted on the turn that runs; an update picks its own in RouteKept
                _current = (_outstanding.Count > 0 ? _outstanding[0] : _woken) ?? _idle;
                ReadFrame(doc.RootElement, events);
                if (_frameTurn is null)
                {
                    // what no turn owns is not kept: the idle state is only where such a frame is read
                    _idle.StartedTools.Clear();
                    _idle.OpenCalls.Clear();
                    _idle.Answer.Clear();
                }

                if (_frameTurn is null && open)
                {
                    foreach (var evt in events) HoldForNextTurn(evt);
                    return [];
                }

                var turn = _frameTurn;
                return [.. events.Select(e => (turn, e))];
            }
        }
        catch (Exception ex) when (WireJson.IsShapeFault(ex))
        {
            return [];
        }
    }

    private void HoldForNextTurn(AgentStreamEvent evt)
    {
        switch (evt)
        {
            case AgentSettingsChanged or SessionCost:
                _pending.RemoveAll(held => held.GetType() == evt.GetType());   // each states the whole, so only the last still holds
                _pending.Add(evt);
                break;
            case AgentTaskStarted or AgentTaskEnded or AgentTaskOutputFile or ChildSessionStarted or ChildSessionEnded or ChildSessionUpdate:
                _pending.Add(evt);
                break;
        }
    }

    /// <summary>Send a prompt on a kept run: the first turn of an idle one, or a word on a busy one when <paramref name="queuedWords"/>.
    /// Decided and sent under one lock, so a woken turn or a held request cannot begin between the look and the frame.</summary>
    /// <param name="text">The prompt's words.</param>
    /// <param name="queuedWords">Whether the door takes a word on a busy run.</param>
    /// <param name="sinkFor">Builds what receives the turn's events, called under the lock with the turn.</param>
    /// <param name="turn">The turn the prompt opened; null when it was refused.</param>
    /// <param name="images">The images beside the words, each inline; the caller asks <see cref="TakesImages"/> first.</param>
    public AcpPromptRefusal TryPrompt(
        string text, bool queuedWords, Func<AcpTurnState, object?> sinkFor, out AcpTurnState? turn, IReadOnlyList<TextAttachment>? images = null)
    {
        lock (_gate)
        {
            turn = null;
            if (!_kept || _phase != Phase.Kept) return AcpPromptRefusal.Over;
            if (_held.Count > 0) return AcpPromptRefusal.RequestHeld;
            if (_woken is not null) return AcpPromptRefusal.WokenRunning;
            // a word sent while a stop is out would be written behind the session/cancel: no word until the stop is answered
            if (_outstanding.Count > 0 && (!queuedWords || _outstanding.Exists(t => t.CancelSent))) return AcpPromptRefusal.Busy;

            // what the readers held from the last turn's updates (a rejected allowance report) is not this turn's failure
            if (_outstanding.Count == 0) _extensions = new AcpExtensionSet(_readers, _time);
            string[] blocks = _systemPending ? [_options.SystemPrompt!, text] : [text];
            _systemPending = false;
            turn = new AcpTurnState { Id = _nextPrompt++, FrameIndex = Volatile.Read(ref _frames), LastSpoke = _time.GetUtcNow() };
            turn.Carried.AddRange(_pending);
            _pending.Clear();
            _idle.Unread.MoveTo(turn.Unread);
            turn.Sink = sinkFor(turn);
            _outstanding.Add(turn);
            Send(AcpFrames.Prompt(turn.Id, _sessionId!, blocks, images));
            return AcpPromptRefusal.None;
        }
    }

    /// <summary>Send a steer on a kept run, decided and sent under one lock as a prompt is; the task completes with the agent's answer,
    /// or at once with the refusal.</summary>
    public Task<AgentSteerResult> TrySteer(string words)
    {
        lock (_gate)
        {
            (string Subtype, string Why)? refusal =
                !_kept || _phase != Phase.Kept ? (AgentRunSubtypes.Over, "the run is not open.")
                : !_steeringOffered ? (AgentRunSubtypes.SteeringUnavailable, "the agent's open did not state _meta.steering.supported.")
                : _held.Count > 0 ? (AgentRunSubtypes.RequestHeld, "a permission request is held for the host, and no record shows a steer beside one.")
                : _woken is not null ? (AgentRunSubtypes.WokenRunning, "the agent's own turn is running, and no record shows a steer into one.")
                : _outstanding.Exists(t => t.CancelSent) ? (AgentRunSubtypes.Busy, "a stop is out, and the cancelled turn would take the words.")
                : null;
            if (refusal is { } no)
                return Task.FromResult(new AgentSteerResult(AgentSteerOutcome.Refused) { Subtype = no.Subtype, Detail = no.Why });

            var id = _nextSteer++;
            var answer = new TaskCompletionSource<AgentSteerResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            _steers[id] = (answer, _outstanding.Count > 0 ? _outstanding[0] : null);
            Send(AcpFrames.Steering(id, _sessionId!, words));
            return answer.Task;
        }
    }

    /// <summary>Send a request of the host's own on a kept run, written under the lock as a prompt is, and wait for its answer.</summary>
    public async Task<AcpExtensionReply> AskAsync(AcpExtensionRequest request, CancellationToken ct)
    {
        var answer = new TaskCompletionSource<AcpExtensionReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        int id;
        lock (_gate)
        {
            if (!_kept || _phase != Phase.Kept) return new AcpExtensionReply(request) { Unanswered = "the run is over." };
            id = _nextAsk++;
            _asks[id] = (request, answer);
            Send(AcpFrames.Extension(id, request));
        }

        // whichever takes it out of _asks first settles it: the answer, the run's end, or the caller here
        using var givenUp = ct.UnsafeRegister(_ =>
        {
            lock (_gate)
            {
                if (!_asks.Remove(id)) return;
            }

            answer.TrySetCanceled(ct);
        }, null);
        return await answer.Task.ConfigureAwait(false);
    }

    /// <summary>Cancel the one sent turn that runs. False, sending nothing, where none runs, a stop is already out, or a word is on
    /// its way: a cancel then loses that word's answer, since the agent keeps what is queued and runs it with its output dropped. A
    /// steer that waits for its answer is such a word.</summary>
    public bool TryCancelRun(out AcpTurnState? turn)
    {
        lock (_gate)
        {
            turn = _outstanding.Count == 1 ? _outstanding[0] : null;
            if (!_kept || _phase != Phase.Kept || turn is null || turn.CancelSent || _sessionId is null || _steers.Count > 0) return false;
            turn.CancelSent = true;
            Send(AcpFrames.Cancel(_sessionId));
            ReleaseHeld(answerCancelled: true);
            return true;
        }
    }

    /// <summary>Whether a sent turn is running, which is when the process's inactivity window counts.</summary>
    public bool SentRunning
    {
        get
        {
            lock (_gate) return _outstanding.Count > 0;
        }
    }

    /// <summary>The conversation's id once opened.</summary>
    public string? SessionId
    {
        get
        {
            lock (_gate) return _sessionId;
        }
    }

    /// <summary>The settings as the agent last stated them; null while it has stated none.</summary>
    public AgentOffers? Offers
    {
        get
        {
            lock (_gate) return _settings.Same(AcpSettings.None) ? null : AcpOffers.Of(_settings);
        }
    }

    /// <summary>Whether the agent said at <c>initialize</c> that a prompt may hold images.</summary>
    public bool TakesImages
    {
        get
        {
            lock (_gate) return _imagesOffered;
        }
    }

    /// <summary>The <c>result</c> of <c>initialize</c>, whole; null until it is answered.</summary>
    public JsonElement? InitializeResult
    {
        get
        {
            lock (_gate) return _initializeResult;
        }
    }

    /// <summary>The <c>result</c> that opened the session, whole; null until it is answered.</summary>
    public JsonElement? OpenResult
    {
        get
        {
            lock (_gate) return _openResult;
        }
    }

    /// <summary>What is left of a woken turn's <paramref name="quiet"/>, or null where none runs or it cannot end by silence yet
    /// because a call it made is open or a request is held for the host.</summary>
    public TimeSpan? WokenQuietLeft(TimeSpan quiet)
    {
        lock (_gate)
        {
            if (_woken is null || _woken.OpenCalls.Count > 0 || _held.Count > 0) return null;
            var left = _woken.LastSpoke + quiet - _time.GetUtcNow();
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }

    /// <summary>End the woken turn if <paramref name="quiet"/> has passed with nothing said; its terminal says
    /// <see cref="AgentRunSubtypes.Quiet"/>.</summary>
    public IReadOnlyList<(AcpTurnState? Turn, AgentStreamEvent Event)> EndWokenIfQuiet(TimeSpan quiet)
    {
        lock (_gate)
        {
            if (WokenQuietLeft(quiet) is not { } left || left > TimeSpan.Zero) return [];
            var woken = _woken!;
            _woken = null;
            woken.Answered = true;
            var said = woken.Answer.Length > 0 ? woken.Answer.ToString() : null;
            return [(woken, new SessionEnded(ProviderVerdict.Ok, false, AgentRunSubtypes.Quiet, _sessionId, said, null))];
        }
    }

    /// <summary>The run is over, by a dispose, a kill or a crash: no request is left to answer, so every held one is released and
    /// its approver's token cancelled, and a frame read after it is ignored.</summary>
    public void Close()
    {
        lock (_gate)
        {
            _phase = Phase.Done;
            ReleaseHeld(answerCancelled: false);
            foreach (var (answer, _) in _steers.Values)
                answer.TrySetResult(new AgentSteerResult(AgentSteerOutcome.Failed) { Detail = "the run ended before the agent answered the steer." });
            _steers.Clear();
            foreach (var (request, answer) in _asks.Values)
                answer.TrySetResult(new AcpExtensionReply(request) { Unanswered = "the run ended before the agent answered." });
            _asks.Clear();
        }
    }

    private void ReadFrame(JsonElement root, List<AgentStreamEvent> events)
    {
        if (_phase == Phase.Done || root.ValueKind != JsonValueKind.Object) return;

        var method = WireJson.String(root, "method");
        if (method is null)
        {
            if (root.TryGetProperty("id", out var responseId) && responseId.ValueKind == JsonValueKind.Number &&
                responseId.TryGetInt32(out var id))
                ReadResponse(id, root, events);
            return;
        }

        if (root.TryGetProperty("id", out var requestId) && requestId.ValueKind is JsonValueKind.Number or JsonValueKind.String)
        {
            ReadRequest(method, requestId, root, events);
            return;
        }

        if (method == "session/update" && _phase is Phase.Configuring or Phase.Prompting or Phase.Kept &&
            WireJson.Object(root, "params") is { } parameters && WireJson.Object(parameters, "update") is { } update)
        {
            if (ForThisSession(parameters))
            {
                if (_phase == Phase.Configuring)
                {
                    ReadSettings(update);
                    return;
                }

                if (_kept) RouteKept(update);
                if (ReadSettings(update)) events.Add(new AgentSettingsChanged(AcpOffers.Of(_settings)));
                ReadUpdate(update, events);
            }
            else if (WireJson.String(parameters, "sessionId") is { } child && _children.TryGetValue(child, out var state))
                ReadChildUpdate(child, state, update, events);
        }
        else if (method != "session/update")
            ReadNotification(method, root, events);
    }

    private void ReadNotification(string method, JsonElement root, List<AgentStreamEvent> events)
    {
        var told = new List<AgentStreamEvent>();
        if (_extensions.ReadNotification(method, root.TryGetProperty("params", out var parameters) ? parameters : default, told))
            Tell(told, events);
        // the agent's sign-in notice says nothing of a turn, and its text is the account's address and organisation: never a sample
        else if (method is not ("auth/status_update" or "_auth/status_update"))
            _current.Unread.Note("notification", method, _line);
    }

    // What an extension said is told where it was read: in the turn that runs, else beside the turns. It begins no turn.
    private void Tell(List<AgentStreamEvent> told, List<AgentStreamEvent> events)
    {
        if (_kept) _frameTurn = _outstanding.Count > 0 ? _outstanding[0] : _woken;
        if (!_kept || _frameTurn is not null) events.AddRange(told);
        else told.ForEach(evt => _betweenTurns?.Invoke(evt));
    }

    // A child's update is read as the session's own would be, with the child's state in place of the turn's, so its words never
    // join the answer and its calls are its own; what it yields is the child's, and its unread frames are the turn's.
    private void ReadChildUpdate(string child, AcpTurnState state, JsonElement update, List<AgentStreamEvent> events)
    {
        if (_kept) RouteKept(update, child: true);
        var turn = _current;
        var own = new List<AgentStreamEvent>();
        _current = state;
        try
        {
            ReadUpdate(update, own);
        }
        finally
        {
            _current = turn;
            state.Unread.MoveTo(turn.Unread);
        }

        events.AddRange(own.Select(evt => new ChildSessionUpdate(child, evt)));
    }

    // A kept run's update belongs to the oldest turn a prompt opened that is not answered, since the agent answers a folded
    // word's earlier prompt at the moment it takes the word and everything after is the later one's. With none running, one of
    // the agent's own words, thoughts, calls or plans is a woken turn beginning; a child's never is, and anything else belongs
    // to no turn.
    private void RouteKept(JsonElement update, bool child = false)
    {
        var kind = WireJson.String(update, "sessionUpdate");
        var turn = _outstanding.Count > 0 ? _outstanding[0] : _woken;
        if (turn is null && !child && kind is "agent_message_chunk" or "agent_thought_chunk" or "plan" or "tool_call")
            turn = BeginWoken();
        if (turn is null) return;
        _frameTurn = turn;
        _current = turn;
        if (kind is "agent_message_chunk" or "agent_thought_chunk" or "plan" or "tool_call" or "tool_call_update")
            turn.LastSpoke = _time.GetUtcNow();
    }

    private AcpTurnState BeginWoken()
    {
        var woken = new AcpTurnState { Id = ++_wokenSeq, Woken = true, LastSpoke = _time.GetUtcNow() };
        woken.Carried.AddRange(_pending);
        _pending.Clear();
        _idle.Unread.MoveTo(woken.Unread);
        woken.Sink = _wokenSink?.Invoke(woken);
        _woken = woken;
        return woken;
    }

    private bool ForThisSession(JsonElement parameters) =>
        string.Equals(WireJson.String(parameters, "sessionId"), _sessionId, StringComparison.Ordinal);

    // ── the client's side of the handshake ───────────────────────────────────

    private void ReadResponse(int id, JsonElement root, List<AgentStreamEvent> events)
    {
        // an error of any other shape is still an error: reading it as none would take a refusal for an answer
        var error = WireJson.Object(root, "error")
            ?? (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var odd) && odd.ValueKind != JsonValueKind.Null ? odd : null);
        var result = WireJson.Object(root, "result") ?? default;
        if (_kept && _phase == Phase.Kept)
        {
            if (id >= ExtensionBase) ReadExtensionReply(id, error, root, events);
            else if (id >= SteerBase) ReadSteerAnswer(id, error, result);
            else if (id >= KeptPromptBase) ReadKeptAnswer(id, error, result, events);
            return;
        }

        switch (id)
        {
            case InitializeId when _phase == Phase.Initializing:
                _initializeResult = Copied(result);
                if (error is { } initializeError) End(events, FailedByError(initializeError));
                else
                {
                    var agent = AcpCapabilities.Read(result);
                    _steeringOffered = agent.Steering;
                    _imagesOffered = agent.Images;
                    Open(agent, events);
                }
                break;

            case OpenId when _phase == Phase.Opening:
                _openResult = Copied(result);
                if (error is { } openError)
                {
                    End(events, FailedByError(openError));
                    break;
                }

                _sessionId = _options.ResumeToken ?? WireJson.String(result, "sessionId");
                if (string.IsNullOrWhiteSpace(_sessionId))
                {
                    End(events, Failed("the agent opened a session and named none", "acp.session.id", AgentFailureKind.Fatal));
                    break;
                }

                // an open that offers nothing says nothing, so it adds no event
                _opened = _settings = AcpSettings.Read(result);
                if (_settings.Offers) events.Add(AcpOffers.Of(_settings));
                Configure(events);
                break;

            case var set when _phase == Phase.Configuring && set == _asked.Id:
                ReadSet(error, result, events);
                break;

            case PromptId when _phase == Phase.Prompting:
                _promptAnswered = true;
                EndPrompt(error, result, events);
                break;
        }
    }

    // A kept run's prompt is answered on its own: its turn ends, the process and the others go on. An earlier prompt answered
    // end_turn with every count 0 while a later word is out is the fold the agent makes when it takes that word (recorded).
    private void ReadKeptAnswer(int id, JsonElement? error, JsonElement result, List<AgentStreamEvent> events)
    {
        var at = _outstanding.FindIndex(turn => turn.Id == id);
        if (at < 0) return;
        var answered = _outstanding[at];
        var later = at < _outstanding.Count - 1;
        _outstanding.RemoveAt(at);
        answered.Answered = true;
        if (answered.CancelSent)
        {
            _stoppedCalls.UnionWith(answered.StartedTools);
            _stoppedCalls.UnionWith(answered.AskedCalls);
        }

        _current = answered;
        _frameTurn = answered;
        EndPrompt(error, result, events, later);
    }

    // A steer's answer says where its words went. Injected cuts the step in flight, so a call the turn had announced may never be
    // finished (recorded), and no longer holds the turn open; a turn the agent began with the words is read as woken, by its first word.
    private void ReadSteerAnswer(int id, JsonElement? error, JsonElement result)
    {
        if (!_steers.Remove(id, out var steer)) return;
        AgentSteerResult answer;
        if (error is { } refused)
            answer = new AgentSteerResult(AgentSteerOutcome.Failed) { Detail = $"the agent answered the steer with an error: {AcpFailure.Words(refused)}" };
        else
        {
            var outcome = WireJson.String(result, "outcome");
            answer = outcome switch
            {
                "injected" => new AgentSteerResult(AgentSteerOutcome.Injected),
                "startedNewTurn" => new AgentSteerResult(AgentSteerOutcome.StartedNewTurn),
                "promptRequired" => new AgentSteerResult(AgentSteerOutcome.PromptRequired),
                _ => new AgentSteerResult(AgentSteerOutcome.Failed)
                    { Detail = $"the agent answered the steer with outcome '{outcome ?? "(none)"}', which this door has no reading for" },
            };
            if (answer.Outcome == AgentSteerOutcome.Injected) steer.Into?.OpenCalls.Clear();
        }

        steer.Answer.TrySetResult(answer);
    }

    private void ReadExtensionReply(int id, JsonElement? error, JsonElement root, List<AgentStreamEvent> events)
    {
        if (!_asks.Remove(id, out var ask)) return;   // its caller gave it up
        var reply = new AcpExtensionReply(ask.Request);
        reply = error is { } refused ? reply with { Error = refused.Clone() }
            : root.TryGetProperty("result", out var result) ? reply with { Result = result.Clone() }
            : reply with { Unanswered = "the agent's answer holds neither a result nor an error." };
        Tell([reply], events);
        ask.Answer.TrySetResult(reply);
    }

    private static JsonElement? Copied(JsonElement result) => result.ValueKind == JsonValueKind.Undefined ? null : result.Clone();

    // ── the settings the turn asks for ───────────────────────────────────────

    // The mode first, then the model, then the effort (D423): a mode may bring a model of its own and a model decides which efforts
    // there are, so each is asked and judged by what the agent says at that point and never by what its open offered. A mode the
    // agent's option does not offer yet may be the asked model's, so the model is then asked before it, and again after it.
    private void Configure(List<AgentStreamEvent> events)
    {
        if (_options.PermissionMode is { Length: > 0 } mode)
        {
            if (_options.Model is { Length: > 0 } && !_settings.OffersMode(mode) && _settings.Find(AcpModelOption.ModeCategory) is not null)
                Want(AcpModelOption.ModelCategory, _options.Model);
            Want(AcpModelOption.ModeCategory, mode);
        }

        Want(AcpModelOption.ModelCategory, _options.Model);
        Want(AcpModelOption.EffortCategory, _options.Effort);
        if (_listedModelsOnly && _options.Model is { Length: > 0 } model && _settings.Find(AcpModelOption.ModelCategory) is { } listed && !listed.Offered.Contains(model))
            End(events, ModelRefused($"the agent does not list model '{model}', and this door takes a listed one only. {OfferedModels()}", "acp.model.not-offered"));
        else NextSet(events);
    }

    private void Want(string category, string? wanted)
    {
        if (wanted is { Length: > 0 }) _wanted.Enqueue((category, wanted));
    }

    // the next set the turn needs, or the prompt
    private void NextSet(List<AgentStreamEvent> events)
    {
        while (_wanted.TryDequeue(out var next))
        {
            if (WhyNotSet(next.Category, next.Wanted) is { } refusal)
            {
                End(events, refusal);
                return;
            }

            // what already stands is not set again, unless a set since may have moved it and the agent did not say
            var now = _settings.Now(next.Category, next.Wanted);
            if (now == next.Wanted && _settingsCurrent) continue;
            Ask(next.Category, next.Wanted, now);
            return;
        }

        // a later set may have moved an earlier one, and the agent said so
        foreach (var (category, wanted) in new[] { (AcpModelOption.ModeCategory, _options.PermissionMode), (AcpModelOption.ModelCategory, _options.Model) })
        {
            if (wanted is not { Length: > 0 } || StandsInstead(category, wanted, listed: false) is not { } other) continue;
            End(events, NotTaken(category, wanted, $"the agent left {Word(category)} '{wanted}' for '{other}' while the other settings were made."));
            return;
        }

        StartPrompt(events);
    }

    private SessionEnded? WhyNotSet(string category, string wanted)
    {
        var option = _settings.Find(category);
        switch (category)
        {
            case AcpModelOption.ModelCategory when option is null:
                return ModelRefused($"the agent states no model option (a config option of category model), so model '{wanted}' cannot be set on it.", "acp.model.no-option");
            case AcpModelOption.EffortCategory when option is null:
                return Refused($"the agent states no effort option (a config option of category {AcpModelOption.EffortCategory}), so effort '{wanted}' cannot be set on it.",
                    AgentProvider.OptionRefusedSubtype);
            case AcpModelOption.ModeCategory when !_settings.OffersMode(wanted):
                string[] modes = [.. (option?.Offered ?? []).Concat(_settings.Modes.Select(m => m.Id)).Distinct()];
                return Refused(modes.Length == 0
                    ? $"the agent states no modes, so permission mode '{wanted}' cannot be set on it."
                    : $"the agent does not offer permission mode '{wanted}'. It offers: {string.Join(", ", modes.Take(MaxOfferedNamed))}.",
                    AgentProvider.OptionRefusedSubtype);
            default:
                return null;
        }
    }

    private void Ask(string category, string wanted, string? now)
    {
        var id = category switch
        {
            AcpModelOption.ModeCategory => SetModeId,
            AcpModelOption.EffortCategory => SetEffortId,
            _ => _modelAsked ? SetModelAgainId : SetModelId,
        };
        _modelAsked |= id == SetModelId;
        var option = _settings.Find(category);
        _asked = (id, category, wanted, now, option?.Offered.Contains(wanted) == true);
        _saidSinceAsked = null;
        _settingsCurrent = false;
        _phase = Phase.Configuring;
        Send(category == AcpModelOption.ModeCategory && !_settings.ModeIsOption(wanted)
            ? AcpFrames.SetMode(id, _sessionId!, wanted)
            : AcpFrames.SetConfigOption(id, _sessionId!, option!.Id, wanted));
    }

    // The agent's answer to a set is the verdict: an error refuses it, unless the agent states a limit or a sign-in there, and so does
    // an answer that puts another value it lists in its place. An id the list does not name is the agent's to accept and to spell
    // (claude-agent-acp answers an alias for a full id), so it is never judged by the list. An answer that says no more is a yes.
    private void ReadSet(JsonElement? error, JsonElement result, List<AgentStreamEvent> events)
    {
        var (_, category, wanted, _, listed) = _asked;
        if (error is { } setError)
        {
            var failure = AcpFailure.FromError(setError, _extensions, _time, out var words);
            var details = WireJson.Object(setError, "data") is { } data ? WireJson.String(data, "details") : null;
            End(events, failure.Kind != AgentFailureKind.Fatal ? FailedByError(setError)
                : category == AcpModelOption.ModelCategory
                    ? ModelRefused($"the agent refused model '{wanted}': {(string.IsNullOrEmpty(details) ? words : $"{words}: {details}")}. {OfferedModels()}", "acp.model.set-refused")
                    : Refused($"the agent refused {Word(category)} '{wanted}': {words}", AgentProvider.OptionRefusedSubtype));
            return;
        }

        if (WireJson.Array(result, "configOptions") is not null)
        {
            _settings = _settings.Restated(result);
            // options that leave out a mode set by session/set_mode say nothing of it: what is held is older than the set, a notice since is not
            var byList = category == AcpModelOption.ModeCategory && !listed;
            _saidSinceAsked = (byList ? _settings.StatedMode : _settings.Find(category)?.Current) ?? _saidSinceAsked;
            _settingsCurrent = true;
        }

        if (_saidSinceAsked is null) _settings = _settings.With(category, wanted);
        if (StandsInstead(category, wanted, listed) is { } other)
        {
            End(events, NotTaken(category, wanted, $"the agent answered {Word(category)} '{other}' to a set of '{wanted}', which it lists.{(category == AcpModelOption.ModelCategory ? " " + OfferedModels() : "")}"));
            return;
        }

        NextSet(events);
    }

    // the value that stands where another was asked for, when that is the agent not taking a value it lists
    private string? StandsInstead(string category, string wanted, bool listed) =>
        _settings.Now(category, wanted) is { } now && now != wanted
        && (listed || category == AcpModelOption.ModeCategory || _settings.Find(category)?.Offered.Contains(wanted) == true)
            ? now
            : null;

    private SessionEnded NotTaken(string category, string wanted, string why) =>
        category == AcpModelOption.ModelCategory ? ModelRefused(why, "acp.model.not-taken") : Refused(why, AgentProvider.OptionRefusedSubtype);

    private static string Word(string category) => category switch
    {
        AcpModelOption.ModeCategory => "permission mode",
        AcpModelOption.EffortCategory => "effort",
        _ => category,
    };

    // Whether an update of the session's own moved a setting. While a set is out, one that shows the setting newly at the value asked
    // for was written after the agent took it, so what it says of the others holds too. One that shows the old value may be older than
    // the set and says nothing; one that shows a third mode is the agent's word against the set, since a mode's answer may say no more.
    private bool ReadSettings(JsonElement update)
    {
        var before = _settings;
        switch (WireJson.String(update, "sessionUpdate"))
        {
            case "current_mode_update" when WireJson.String(update, "currentModeId") is { Length: > 0 } mode:
                _settings = _settings.With(AcpModelOption.ModeCategory, mode);
                break;
            case "config_option_update":
                _settings = _settings.Restated(update);
                if (_phase == Phase.Configuring && _asked.Before != _asked.Wanted && _settings.Now(_asked.Category, _asked.Wanted) == _asked.Wanted)
                    _settingsCurrent = true;
                break;
            default:
                return false;
        }

        if (_phase == Phase.Configuring && _asked.Category == AcpModelOption.ModeCategory
            && _settings.Now(_asked.Category, _asked.Wanted) is { } now && now != _asked.Before) _saidSinceAsked = now;
        return !_settings.Same(before);
    }

    // The session is announced only once it is ready to be prompted, so a turn refused before this point shows the
    // caller nothing and its delivery reads NeverSent.
    private void StartPrompt(List<AgentStreamEvent> events)
    {
        if (!_settings.Same(_opened)) events.Add(new AgentSettingsChanged(AcpOffers.Of(_settings)));
        events.Add(new SessionStarted(_sessionId!));
        if (_kept)
        {
            _phase = Phase.Kept;
            return;
        }

        _phase = Phase.Prompting;
        string[] blocks = string.IsNullOrEmpty(_options.SystemPrompt) || AgentResumeToken.HoldsSystemPrompt(_options)
            ? [_options.Prompt]
            : [_options.SystemPrompt, _options.Prompt];
        Volatile.Write(ref _promptFrame, Volatile.Read(ref _frames));
        Send(AcpFrames.Prompt(PromptId, _sessionId!, blocks));
    }

    private string OfferedModels()
    {
        var offered = _settings.Find(AcpModelOption.ModelCategory)?.Offered ?? [];
        return offered.Count == 0
            ? "It lists no model."
            : $"It offers: {string.Join(", ", offered.Take(MaxOfferedNamed))}{(offered.Count > MaxOfferedNamed ? ", …" : "")}.";
    }

    private static SessionEnded ModelRefused(string why, string by) =>
        new(ProviderVerdict.Unsupported, true, AgentProvider.OptionRefusedSubtype, null, null, why)
        {
            Failure = AgentFailureReading.ModelRefused(by),
        };

    private void Open(AcpCapabilities agent, List<AgentStreamEvent> events)
    {
        if (agent.ProtocolVersion is { } version && version != AcpFrames.ProtocolVersion)
        {
            End(events, Refused($"the agent answers ACP protocol version {version}; this door speaks {AcpFrames.ProtocolVersion}.",
                AcpAgentSession.ProtocolVersionSubtype));
            return;
        }

        var method = "session/new";
        if (_options.ResumeToken is not null)
        {
            if (agent.ResumeMethod is not { } resumeMethod)
            {
                End(events, Refused("the agent states neither sessionCapabilities.resume nor loadSession, so it cannot continue a conversation.",
                    AgentProvider.OptionRefusedSubtype));
                return;
            }
            method = resumeMethod;
        }

        if (AcpFrames.McpServers(_options.McpServers, agent, out var refusal) is not { } servers)
        {
            End(events, Refused(refusal!, AgentProvider.OptionRefusedSubtype));
            return;
        }

        _phase = Phase.Opening;
        Send(AcpFrames.Open(OpenId, method, _options.ResumeToken, _cwd, servers, _sessionMeta));
    }

    // A tool policy is a gate on what the agent ASKS to do: ReadOnly rejects every request, Write allows each one
    // once and never for good, unless a write turn has an approver, which answers instead. An agent in a mode that
    // asks for nothing is gated by its mode, not by this.
    private void ReadRequest(string method, JsonElement id, JsonElement root, List<AgentStreamEvent> events)
    {
        if (method != "session/request_permission")
        {
            _current.Unread.Note("request", method, _line);
            Send(AcpFrames.MethodNotFound(id, method));
            return;
        }

        ReadPermission(id, WireJson.Object(root, "params") ?? default, events);
    }

    private void ReadPermission(JsonElement id, JsonElement parameters, List<AgentStreamEvent> events)
    {
        var session = WireJson.String(parameters, "sessionId");
        var child = session is not null && _children.ContainsKey(session) ? session : null;
        var toolCall = WireJson.Object(parameters, "toolCall");
        var callId = toolCall is { } c ? WireJson.String(c, "toolCallId") : null;
        if (!IsOursToGive(session, child, callId))
        {
            Send(AcpFrames.PermissionCancelled(id));
            return;
        }

        // with no turn running, a request is the agent's own turn beginning, as its first word would be
        if (_kept && _outstanding.Count == 0 && _woken is null) BeginWoken();
        _current = _kept ? (_outstanding.Count > 0 ? _outstanding[0] : _woken!) : _current;
        if (callId is not null) _current.AskedCalls.Add(callId);
        ShowAskedCall(toolCall, callId, child, events);
        var offered = OfferedOptions(parameters);
        if (_approver is null || _options.ToolPolicy == AgentToolPolicy.ReadOnly)
        {
            Send(PermissionAnswer(id, _options.ToolPolicy == AgentToolPolicy.ReadOnly ? AcpPermissionAnswer.Deny : AcpPermissionAnswer.Approve, offered));
            return;
        }

        var requestId = id.GetRawText();
        var asked = new PermissionRequested(requestId, callId);
        events.Add(child is null ? asked : new ChildSessionUpdate(child, asked));
        if (_kept) _frameTurn = _current;
        Hold(new HeldPermission(id.Clone(), new CancellationTokenSource(_permissionWindow, _time), _pause?.Hold()),
            new AcpPermissionRequest(session!, toolCall is { } call ? call.GetRawText() : "{}", offered) { RequestId = requestId });
    }

    // Whether a request is still a question to anyone here (D423). What is not is answered cancelled: another session's, one made
    // while the session is still being opened, one after a stop, and one for a call of a turn a stop ended, which must not begin a turn.
    private bool IsOursToGive(string? session, string? child, string? callId)
    {
        if (session is null || child is null && session != _sessionId)
        {
            _logger.LogWarning("an ACP permission request names a session that is not this one; it is cancelled");
            _current.Unread.Note("request", "session/request_permission", _line);
            return false;
        }

        if (_phase != (_kept ? Phase.Kept : Phase.Prompting))
        {
            _current.Unread.Note("request", "session/request_permission", _line);
            return false;
        }

        return !_cancelSent && !_outstanding.Exists(t => t.CancelSent) && (callId is null || !_stoppedCalls.Contains(callId));
    }

    // an agent asks about a call it has finished writing, so one still held is shown, the session's own or a child's
    private void ShowAskedCall(JsonElement? toolCall, string? id, string? child, List<AgentStreamEvent> events)
    {
        if (toolCall is not { } asked || id is null) return;
        var held = (child is null ? _current : _children[child]).Held;
        held.Write(id, asked);
        if (held.Take(id) is not { } call) return;
        events.Add(child is null ? call : new ChildSessionUpdate(child, call));
        if (_current != _idle) _frameTurn = _current;
    }

    private static IReadOnlyList<AcpPermissionOption> OfferedOptions(JsonElement parameters)
    {
        var offered = new List<AcpPermissionOption>();
        if (WireJson.Array(parameters, "options") is not { } options) return offered;
        foreach (var option in options.EnumerateArray())
        {
            if (WireJson.String(option, "optionId") is { } optionId)
                offered.Add(new AcpPermissionOption(optionId, WireJson.String(option, "name") ?? "", WireJson.String(option, "kind") ?? ""));
        }
        return offered;
    }

    // The agent's options hold what was asked: approve is the allow_once and deny the reject_once, never the option of either that
    // lasts, which only a named id reaches and only when offered. No such option, and the protocol's own way to say no is cancelled.
    private static string PermissionAnswer(JsonElement id, AcpPermissionAnswer? answer, IReadOnlyList<AcpPermissionOption> offered)
    {
        if (answer is { Cancels: true }) return AcpFrames.PermissionCancelled(id);
        var once = answer is { Approves: true } ? "allow_once" : "reject_once";
        var chosen = answer?.OptionId is { } named && offered.Any(o => o.OptionId == named)
            ? named
            : offered.FirstOrDefault(o => o.Kind == once)?.OptionId;
        return chosen is null ? AcpFrames.PermissionCancelled(id) : AcpFrames.PermissionSelected(id, chosen);
    }

    // ── a request held for the host ──────────────────────────────────────────

    // One held request is answered once: whichever of the approver, the window, the caller's cancel or the turn's end
    // takes it out of _held first. The approver runs off the reading loop and off the lock, since it may block, and
    // its token is cancelled outside the lock too, since a host's callback on it is not ours.
    private void Hold(HeldPermission held, AcpPermissionRequest request)
    {
        _held.Add(held);
        var token = held.Window.Token;
        _ = Task.Run(async () =>
        {
            AcpPermissionAnswer? answer = null;
            try
            {
                answer = await _approver!.ApproveAsync(request, token).WaitAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // the window passed, or the turn went away: a refusal, or nothing to send
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "an ACP permission approver failed; the request is refused");
            }

            lock (_gate)
            {
                if (!_held.Remove(held)) return;
                Send(PermissionAnswer(held.Id, answer, request.Options));
                if (_woken is not null) _woken.LastSpoke = _time.GetUtcNow();   // the turn goes on from here, so its quiet counts from here
            }
            held.Pause?.Dispose();
            held.Window.Dispose();
            _wokenMoved?.Invoke();
        });
    }

    private void ReleaseHeld(bool answerCancelled)
    {
        var released = _held.ToList();
        _held.Clear();
        if (answerCancelled)
        {
            foreach (var held in released) Send(AcpFrames.PermissionCancelled(held.Id));
        }
        if (released.Count == 0) return;
        _ = Task.Run(() =>
        {
            foreach (var held in released)
            {
                held.Pause?.Dispose();
                held.Window.Cancel();
                held.Window.Dispose();
            }
        });
    }

    private sealed record HeldPermission(JsonElement Id, CancellationTokenSource Window, IDisposable? Pause);

    // ── the prompt's updates ─────────────────────────────────────────────────

    private void ReadUpdate(JsonElement update, List<AgentStreamEvent> events)
    {
        switch (WireJson.String(update, "sessionUpdate"))
        {
            case "agent_message_chunk" when ChunkText(update) is { } text:
                // a stamped chunk is a child's: it is not the session's answer
                if (ParentOf(update) is not { } textParent) _current.Answer.Append(text);
                events.Add(new TextDelta(text) { ParentCallId = ParentOf(update) });
                break;

            case "agent_thought_chunk" when ChunkText(update) is { } thought:
                events.Add(new Thinking(thought) { ParentCallId = ParentOf(update) });
                break;

            // a known kind without the member it is read by is unread: an absent entries list is no statement that the plan is empty
            case "plan" when WireJson.Array(update, "entries") is not null:
                events.Add(new PlanUpdated(ReadPlan(update)));
                break;

            case "tool_call" when WireJson.String(update, "toolCallId") is not null:
                ReadToolCall(update, events);
                break;

            case "tool_call_update" when WireJson.String(update, "toolCallId") is not null:
                ReadToolUpdate(update, events);
                break;

            case "usage_update":
                events.AddRange(_current.Held.TakeWritten());   // the message that made the calls is written
                AddContext(update, events);
                break;

            // the frames for work the agent backgrounds, which only a kept run asks for (AIR's asyncTasks): its tool call's own
            // result says nothing of the work's end, and the adapter says stopped and then completed in one breath for a task
            // that finished by itself, so each differing ending is an event and the last is the ending
            case "async_task_spawned" when _kept && WireJson.String(update, "asyncTaskId") is { } spawned:
                if (_tasksStarted.Add(spawned))
                {
                    var spawnCall = WireJson.String(update, "toolCallId");
                    if (spawnCall is not null) _taskCalls[spawned] = spawnCall;
                    events.Add(new AgentTaskStarted(spawned, WireJson.String(update, "taskType"),
                        WireJson.String(update, "description") ?? WireJson.String(update, "name"), spawnCall));
                }
                AddOutputFile(update, spawned, events);
                break;

            case "async_task_state_update" when _kept && WireJson.String(update, "asyncTaskId") is { } stated:
                AddOutputFile(update, stated, events);
                if (WireJson.String(update, "state") is { } state and not ("running" or "paused")
                    && !(_tasksEnded.TryGetValue(stated, out var before) && before == state))
                {
                    _tasksEnded[stated] = state;
                    events.Add(new AgentTaskEnded(stated, state) { CallId = _taskCalls.GetValueOrDefault(stated) });
                }
                break;

            // a child agent as a session of its own, which only a door registered for it declares (AcpChildSessions); its updates
            // are read under its own id from here on, and an end is an event each time the agent's word for it changes
            case "subagent_spawned" when _childSessions && WireJson.String(update, "subagentSessionId") is { Length: > 0 } spawnedChild:
                if (_children.TryAdd(spawnedChild, new AcpTurnState()))
                    events.Add(new ChildSessionStarted(spawnedChild, WireJson.String(update, "name"), WireJson.String(update, "task")));
                break;

            case "subagent_state_update" when _childSessions && WireJson.String(update, "subagentSessionId") is { } endedChild:
                if (WireJson.String(update, "state") is { } childState and not ("running" or "paused")
                    && !(_childEnds.TryGetValue(endedChild, out var childBefore) && childBefore == childState))
                {
                    _childEnds[endedChild] = childState;
                    ShowChildsHeld(endedChild, events);
                    events.Add(new ChildSessionEnded(endedChild, childState));
                }
                break;

            // known updates that carry nothing a turn reports; a mode's or an option's change is read before this, for the session's own
            case "user_message_chunk" or "available_commands_update" or "current_mode_update" or "config_option_update"
                or "session_info_update":
                break;

            // a progress frame names the file the task's output goes to, and nothing else a turn reports
            case "async_task_progress" when _kept:
                if (WireJson.String(update, "asyncTaskId") is { } progressed) AddOutputFile(update, progressed, events);
                break;

            case { } other:
                _current.Unread.Note("session/update", other, _line);
                break;
        }

        _extensions.ReadUpdate(update, events);
    }

    private void AddOutputFile(JsonElement update, string taskId, List<AgentStreamEvent> events)
    {
        if (WireJson.String(update, "outputFilePath") is { Length: > 0 } path && _taskOutputs.Add((taskId, path)))
            events.Add(new AgentTaskOutputFile(taskId, path));
    }

    private void AddContext(JsonElement update, List<AgentStreamEvent> events)
    {
        long? used = WireJson.Int64(update, "used"), size = WireJson.Int64(update, "size");
        if (used is not null || size is not null) events.Add(new ContextReading(used, size, _time.GetUtcNow()));
        if (WireJson.Object(update, "cost") is { } cost && cost.TryGetProperty("amount", out var amount)
            && amount.ValueKind == JsonValueKind.Number && amount.TryGetDecimal(out var total))
            events.Add(new SessionCost(total, WireJson.String(cost, "currency")));
    }

    // claude-agent-acp stamps what a child it did not declare as a session sends on the root session with the call that spawned it
    private static string? ParentOf(JsonElement update) =>
        WireJson.Object(update, "_meta") is { } meta && WireJson.Object(meta, "claudeCode") is { } claude
            ? WireJson.String(claude, "parentToolUseId")
            : null;

    private static string? ChunkText(JsonElement update) =>
        WireJson.Object(update, "content") is { } content && WireJson.String(content, "type") == "text"
            ? WireJson.String(content, "text")
            : null;

    private static IReadOnlyList<PlanEntry> ReadPlan(JsonElement update)
    {
        var entries = new List<PlanEntry>();
        if (WireJson.Array(update, "entries") is not { } list) return entries;
        foreach (var entry in list.EnumerateArray())
        {
            if (WireJson.String(entry, "content") is { } content)
                entries.Add(new PlanEntry(content, WirePlan.Status(WireJson.String(entry, "status"))));
        }
        return entries;
    }

    // The tool step's NAME is the protocol's own kind (read, edit, execute…) and its payload the update's whole
    // object, so which tool ran is in the payload's title and rawInput, not in the name.
    private void ReadToolCall(JsonElement update, List<AgentStreamEvent> events)
    {
        if (WireJson.String(update, "toolCallId") is not { } id) return;
        if (_outstanding.Contains(_current)) _stoppedCalls.Remove(id);   // a prompted turn that makes the call again makes it its own
        if (_current.StartedTools.Add(id))
        {
            events.AddRange(_current.Held.TakeWritten(ParentOf(update)));   // a message's calls are written one after another
            if (AcpHeldCalls.IsUnwritten(update)) _current.Held.Hold(id, update, ParentOf(update));
            else events.Add(new ToolCall(ToolName(update), update.GetRawText(), id) { ParentCallId = ParentOf(update) });
        }
        else ReadHeld(id, update, events);

        if (IsFinished(update, out var failed))
        {
            _current.OpenCalls.Remove(id);
            events.Add(new ToolResult(id, update.GetRawText(), failed) { ParentCallId = ParentOf(update) });
        }
        else
            _current.OpenCalls.Add(id);
    }

    private void ReadHeld(string id, JsonElement update, List<AgentStreamEvent> events)
    {
        _current.Held.Write(id, update);
        if (AcpHeldCalls.IsUnderWay(update) && _current.Held.Take(id) is { } call) events.Add(call);
    }

    private void ShowChildsHeld(string child, List<AgentStreamEvent> events)
    {
        if (_children.TryGetValue(child, out var state))
            events.AddRange(state.Held.TakeAll().Select(call => new ChildSessionUpdate(child, call)));
    }

    private void ReadToolUpdate(JsonElement update, List<AgentStreamEvent> events)
    {
        if (WireJson.String(update, "toolCallId") is not { } id) return;
        ReadHeld(id, update, events);
        if (!IsFinished(update, out var failed))
        {
            if (WireJson.String(update, "status") is "pending" or "in_progress") _current.OpenCalls.Add(id);
            return;
        }

        _current.OpenCalls.Remove(id);
        if (_current.StartedTools.Add(id)) events.Add(new ToolCall(ToolName(update), update.GetRawText(), id) { ParentCallId = ParentOf(update) });   // never seen start: still visible
        events.Add(new ToolResult(id, update.GetRawText(), failed) { ParentCallId = ParentOf(update) });
    }

    private static string ToolName(JsonElement update) =>
        WireJson.String(update, "kind") ?? WireJson.String(update, "title") ?? "tool";

    private static bool IsFinished(JsonElement update, out bool failed)
    {
        var status = WireJson.String(update, "status");
        failed = status == "failed";
        return status is "completed" or "failed";
    }

    // ── the end of the turn ──────────────────────────────────────────────────

    private void EndPrompt(JsonElement? error, JsonElement result, List<AgentStreamEvent> events, bool laterOutstanding = false)
    {
        events.AddRange(_kept ? _current.Held.TakeAll() : HeldIn(_current));   // a kept run's child outlives the turn
        if (error is { } promptError)
        {
            End(events, FailedByError(promptError, _current.Answer.ToString()));
            return;
        }

        if (WireJson.Object(result, "usage") is { } usage) AddUsage(usage, events);

        // codex-acp ends a failed turn end_turn and says the failure only as a field of this answer (when the client
        // declared it): a reader states it, whatever the stop reason
        var stopReason = WireJson.String(result, "stopReason");
        if (_extensions.ReadTurnEnd(result) is { Count: > 0 } stated)
        {
            var failure = AcpFailure.FromStatedEnd(stated, _extensions, _time, out var statedWords);
            End(events, new SessionEnded(AcpFailure.VerdictOf(failure, statedWords), true, "session-failure", _sessionId, null, statedWords)
                { Failure = failure });
            return;
        }

        switch (stopReason)
        {
            case "end_turn":
                End(events, new SessionEnded(ProviderVerdict.Ok, false, laterOutstanding && UsageIsZero(result) ? AgentRunSubtypes.Folded : null,
                    _sessionId, _current.Answer.Length > 0 ? _current.Answer.ToString() : null, null));
                break;
            case "refusal":
                End(events, new SessionEnded(ProviderVerdict.Refused, true, "refusal", _sessionId, null, "the agent refused the prompt (stopReason refusal)")
                    { Failure = new AgentFailure(AgentFailureKind.Fatal, "acp.stopReason=refusal") });
                break;
            default:
                // cancelled (the caller's, or the agent's own), max_tokens, max_turn_requests, or a word not in the schema
                End(events, Failed($"the turn ended with stopReason {stopReason ?? "(none)"}", $"acp.stopReason={stopReason}",
                    AgentFailureKind.Fatal, subtype: stopReason));
                break;
        }
    }

    // a fold's answer states no work done: no usage, or every count 0 (recorded: the earlier prompt of a folded word)
    private static bool UsageIsZero(JsonElement result) =>
        WireJson.Object(result, "usage") is not { } usage
        || ReadUsage(usage) is { Input: null or 0, Output: null or 0, CacheRead: null or 0, CacheCreate: null or 0 };

    private static WireUsage ReadUsage(JsonElement usage) => new(
        WireJson.Int64(usage, "inputTokens"), WireJson.Int64(usage, "outputTokens"),
        WireJson.Int64(usage, "cachedReadTokens"), WireJson.Int64(usage, "cachedWriteTokens"));

    // codex-acp's counts exclude what it read from a cache, claude's do not: the figures are the agent's own,
    // and only a count the agent sent is a number
    private void AddUsage(JsonElement usage, List<AgentStreamEvent> events)
    {
        var (input, output, cacheRead, cacheWrite, _) = ReadUsage(usage);
        if (input is not null && output is not null)
            events.Add(new UsageFinal(input.Value, output.Value, cacheRead ?? 0, cacheWrite ?? 0, Model: null));
        events.Add(new UsageReading(input, output, cacheRead, cacheWrite, UsageReading.Tokens, UsageScope.Turn, _time.GetUtcNow()));
    }

    private SessionEnded FailedByError(JsonElement error, string? said = null)
    {
        var failure = AcpFailure.FromError(error, _extensions, _time, out var words, said);
        return new SessionEnded(AcpFailure.VerdictOf(failure, AcpFailure.IsAnswer(words, said) ? null : words), true, "jsonrpc-error", _sessionId, null, words) { Failure = failure };
    }

    private SessionEnded Failed(string why, string by, AgentFailureKind kind, string? subtype = null) =>
        new(ProviderVerdict.Failed, true, subtype, _sessionId, null, why) { Failure = new AgentFailure(kind, by) };

    private SessionEnded Refused(string why, string subtype) =>
        new(ProviderVerdict.Unsupported, true, subtype, null, null, why)
        {
            Failure = new AgentFailure(AgentFailureKind.Fatal, "refused-after-initialize"),
        };

    // The terminal ends the conversation with the agent: stdin closes so it can go.
    private void End(List<AgentStreamEvent> events, SessionEnded terminal)
    {
        events.Add(terminal);
        if (_kept && _phase == Phase.Kept)
        {
            // a kept run's turn ends alone: the process stays up, so a request nobody is left to answer is answered, or it would wait on
            if (_outstanding.Count == 0 && _woken is null) ReleaseHeld(answerCancelled: true);
            return;
        }

        _phase = Phase.Done;
        ReleaseHeld(answerCancelled: false);
        _outbox.TryComplete();
    }

    private void Send(string frame)
    {
        if (_outbox.TryWrite(frame)) Interlocked.Increment(ref _frames);
    }
}
