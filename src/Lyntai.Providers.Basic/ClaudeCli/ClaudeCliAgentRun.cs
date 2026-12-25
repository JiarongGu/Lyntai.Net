using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Lyntai.Agents;
using Lyntai.Inference;
using Lyntai.Inference.Cli;
using Lyntai.Processes;
using Lyntai.Providers.Basic;

namespace Lyntai.Providers.ClaudeCli;

/// <summary>An <see cref="IAgentRun"/> over the <c>claude</c> CLI with its stdin held open (<c>-p --input-format stream-json</c>): one
/// process, a user line per turn, each turn ended by its <c>result</c>. The open is the spawn, so the run's session id is null until
/// the CLI's first <c>system/init</c>, which it says with the first turn. A pump reads the CLI's lines and hands them to the turn that
/// runs. With none running: what the CLI says before the first line leads the first turn, a task's line waits for the next turn, the
/// CLI's own speech is unread on the next turn and refuses a line until a <c>result</c> closes it, and anything else is dropped. The
/// process's inactivity window counts only while a sent turn runs.
/// <para><b>A word</b>, a line sent while a turn runs, lands where the CLI's echo of it (<c>--replay-user-messages</c>) falls: before
/// the running turn's <c>result</c> it folded into that turn, which ends <see cref="AgentRunSubtypes.Folded"/> while the word owns the
/// rest; a <c>result</c> first makes it the next turn. One line at a time is out without its echo, so an echo names one line: a word
/// sent before the CLI took the earlier line up waits here, and a CLI that echoes nothing answers it as an ordinary next turn.</para></summary>
internal sealed class ClaudeCliAgentRun : IAgentRun
{
    /// <summary>How long the CLI has to answer an interrupt, or to leave once its stdin closes, before it is killed.</summary>
    internal static readonly TimeSpan DefaultStopGrace = TimeSpan.FromSeconds(5);

    /// <summary>What a run needs of the door that opens it. <paramref name="TempFiles"/> are deleted when the run ends.</summary>
    internal sealed record Host(
        IProcessRunner Runner, string Exe, IReadOnlyList<string> Arguments, string? WorkingDirectory,
        IReadOnlyDictionary<string, string?>? Environment, TimeSpan Inactivity, TimeSpan StopGrace, TimeProvider Time,
        IReadOnlyList<string> TempFiles);

    private sealed class TurnSink
    {
        public TurnSink(string prompt, Func<int> written, Func<IReadOnlyList<AgentUnreadFrame>> unread)
        {
            Prompt = prompt;
            Watch = new CliAgentLoop.TurnWatch(false, () => Line >= 0 && written() > Line, () => Answered, () => Running ? unread() : []);
            Turn = new AgentRunTurn(AgentRunTurnOrigin.Sent, Events.Reader.ReadAllAsync(), Ended.Task);
        }

        public string Prompt { get; }

        // the line's place in stdin; -1 while the run still holds it
        public int Line { get; set; } = -1;

        // what the CLI says is this turn's; false for a word that has not landed
        public bool Running { get; set; }

        // the CLI echoed the line, which it does when it takes the line up and not when the line is written
        public bool TakenUp { get; set; }

        public CliAgentLoop.TurnWatch Watch { get; }

        public Channel<AgentStreamEvent> Events { get; } = Channel.CreateUnbounded<AgentStreamEvent>(new UnboundedChannelOptions { SingleReader = true });

        public TaskCompletionSource<SessionEnded> Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public AgentRunTurn Turn { get; }

        // the CLI's result, or its echo of the line, answers the line: it read it, whatever the turn showed before
        public bool Answered { get; set; }
    }

    // a stop is settled once the CLI has answered the interrupt AND the turn it cut has ended, in either order
    private sealed class Stop(string id)
    {
        public string Id { get; } = id;

        public bool Answered { get; set; }

        public bool TurnEnded { get; set; }
    }

    private readonly Host _host;
    private readonly StreamJsonAgentReader _reader;
    private readonly Channel<string> _outbox = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _kill = new();
    private readonly CancellationToken _killToken;
    private readonly InactivityPause _pause = new();
    private readonly object _gate = new();
    private readonly object _windowGate = new();
    // never written: no record shows the CLI starting a turn of its own on held stdin, so none is offered
    private readonly Channel<AgentRunTurn> _woken = Channel.CreateBounded<AgentRunTurn>(1);
    private readonly TaskCompletionSource _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<SessionEnded> _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    // the words that have not landed, in the order sent; only the first may be on the wire
    private readonly Queue<TurnSink> _words = new();
    private List<AgentStreamEvent> _held = [];
    private TurnSink? _current;
    private Stop? _stop;
    private SessionEnded? _cause;
    private IDisposable? _idleHold;
    private Task _pump = Task.CompletedTask;
    private string? _killReason;
    private int _queued;
    private int _written;
    private int _stops;
    private int _disposing;
    private bool _sent;
    private bool _speaking;

    private ClaudeCliAgentRun(Host host)
    {
        _killToken = _kill.Token;
        _host = host;
        _reader = new StreamJsonAgentReader(host.Time);
    }

    /// <summary>Spawn the CLI and return the run idle once the runner has started it, or already over when it could not.</summary>
    public static async Task<IAgentRun> OpenAsync(Host host, CancellationToken ct)
    {
        var run = new ClaudeCliAgentRun(host);
        run.Start();
        try
        {
            await run._opened.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            run.Kill("the open was cancelled");
            await KeptRuns.GoneAsync(run._pump, host.StopGrace, host.Time).ConfigureAwait(false);
            throw;
        }

        return run;
    }

    private void Start()
    {
        Window();   // idle from the spawn: until a line is sent, the CLI's silence is the host's wait
        IAsyncEnumerable<string> lines;
        try
        {
            lines = _host.Runner.ExchangeLinesAsync(_host.Exe, _host.Arguments, Frames(_outbox.Reader.ReadAllAsync(CancellationToken.None)),
                _pause, _host.Inactivity, workingDirectory: _host.WorkingDirectory, environment: _host.Environment, ct: _killToken);
        }
        catch (NotSupportedException ex)
        {
            Over(CliAgentLoop.Refused("runner-unsupported", ex.Message));
            return;
        }

        _pump = Task.Run(() => PumpAsync(lines));
    }

    /// <inheritdoc />
    public string? SessionId => _reader.SessionId;

    /// <inheritdoc />
    public Task<SessionEnded> Ended => _ended.Task;

    /// <inheritdoc />
    public IAsyncEnumerable<AgentRunTurn> WokenTurns => _woken.Reader.ReadAllAsync();

    /// <inheritdoc />
    public Task<AgentRunTurn> SendAsync(AgentPrompt prompt, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        ct.ThrowIfCancellationRequested();
        if (prompt.Images.Count > 0) return Refused(AgentRunSubtypes.ImagesUnavailable, "this door sends a prompt's words alone.");
        AgentRunTurn turn;
        lock (_gate)
        {
            if (_cause is not null) return Task.FromResult(KeptRuns.Over(_cause, SessionId));
            if (_stop is not null)
                return Refused(AgentRunSubtypes.Busy, "a stop is out: the stopped turn's end and the CLI's answer to the interrupt are both awaited.");
            if (_current is null && _speaking)
                return Refused(AgentRunSubtypes.WokenRunning, "the CLI is speaking with no turn of the host's running, and no record shows a line sent into its own turn.");

            var sink = new TurnSink(prompt.Text, () => Volatile.Read(ref _written), _reader.Unread);
            if (_current is null) Begin(sink);
            else
            {
                _words.Enqueue(sink);
                Feed();
            }

            turn = sink.Turn;
        }

        Window();
        return Task.FromResult(turn);
    }

    /// <inheritdoc />
    public Task<bool> StopAsync(CancellationToken ct = default)
    {
        Stop stop;
        lock (_gate)
        {
            // no record shows what an interrupt does to a line the CLI has queued, so none is sent with a word on its way
            if (_cause is not null || _current is null || _stop is not null || _words.Count > 0) return Task.FromResult(false);
            stop = _stop = new Stop($"lyntai-interrupt-{++_stops}");
            Write(InterruptLine(stop.Id));
        }

        // a CLI that never answers its interrupt ends the run, as the protocol door ends one that never answers its cancel
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(_host.StopGrace, _host.Time, _killToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            bool answered;
            lock (_gate) answered = stop.Answered;
            if (!answered) Kill("the claude CLI did not answer its interrupt within its grace");
        });
        return Task.FromResult(true);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposing, 1) != 0)
        {
            await _ended.Task.ConfigureAwait(false);   // the first dispose always ends the run, and a caller here waits for that too
            return;
        }

        _outbox.Writer.TryComplete();   // stdin closes, which ends the CLI's session
        try
        {
            await _pump.WaitAsync(_host.StopGrace, _host.Time).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Kill("the claude CLI did not leave within its grace after the run was disposed");
            if (!await KeptRuns.GoneAsync(_pump, _host.StopGrace, _host.Time).ConfigureAwait(false)) _killReason += KeptRuns.StillRunning;
        }

        Over(DisposedEnd());
    }

    // a dispose that had to kill the CLI still ends Disposed, as IAgentRun.Ended promises: the kill is the detail
    private SessionEnded DisposedEnd() => new(ProviderVerdict.Ok, false, AgentRunSubtypes.Disposed, SessionId, null, _killReason);

    // ── the wire ─────────────────────────────────────────────────────────────

    // RECORDED (a host's stream-json note, 2.1.281; study §11.4, 2.1.325): no priority and no id. An idle CLI takes it as the next
    // turn's prompt; a busy one folds it in at a tool step, or takes it as the next turn after a streaming one
    private static string UserLine(string prompt) => new JsonObject
    {
        ["type"] = "user",
        ["message"] = new JsonObject
        {
            ["role"] = "user",
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = prompt }),
        },
    }.ToJsonString();

    // RECORDED (the same note): answered by a control_response naming the id, the cut turn ending on its own result
    private static string InterruptLine(string id) => new JsonObject
    {
        ["type"] = "control_request",
        ["request_id"] = id,
        ["request"] = new JsonObject { ["subtype"] = "interrupt" },
    }.ToJsonString();

    private void Write(string line)
    {
        if (_outbox.Writer.TryWrite(line)) _queued++;
    }

    // ── the pump ─────────────────────────────────────────────────────────────

    private async IAsyncEnumerable<string> Frames(IAsyncEnumerable<string> lines, [EnumeratorCancellation] CancellationToken ct = default)
    {
        _opened.TrySetResult();   // a runner asks for stdin only once it has started the process: the open is the spawn
        var index = 0;
        await foreach (var line in lines.WithCancellation(ct).ConfigureAwait(false))
        {
            yield return line;
            Volatile.Write(ref _written, ++index);
        }
    }

    private async Task PumpAsync(IAsyncEnumerable<string> lines)
    {
        SessionEnded ended;
        try
        {
            await foreach (var line in lines.ConfigureAwait(false))
            {
                lock (_gate) Route(line);
                Window();
            }

            ended = Volatile.Read(ref _disposing) == 1
                ? DisposedEnd()
                : new SessionEnded(ProviderVerdict.Failed, true, "process-exited", SessionId, null, "the claude CLI's process ended while the run was open.")
                    { Failure = new AgentFailure(AgentFailureKind.Fatal, "process.exited") };
        }
        catch (Exception ex)
        {
            ended = Fault(ex);
        }

        Over(ended);
    }

    // Under the gate, in the wire's order.
    private void Route(string line)
    {
        if (_cause is not null) return;
        var events = _reader.ReadRun(line, out var frame);
        if (frame.Kind == StreamJsonAgentReader.RunFrameKind.ControlResponse)
        {
            if (_stop is { } stop && string.Equals(frame.RequestId, stop.Id, StringComparison.Ordinal))
            {
                stop.Answered = true;
                Settle();
            }
            return;
        }

        if (frame.Kind == StreamJsonAgentReader.RunFrameKind.Replay)
        {
            TakeUp(frame.Words);
            return;
        }

        if (_current is { } turn)
        {
            foreach (var evt in events)
            {
                if (evt is SessionEnded ended)
                {
                    turn.Answered = true;
                    EndTurn(turn, CliAgentLoop.Stamp(ended, turn.Watch));
                    return;
                }

                turn.Watch.See(evt);
                turn.Events.Writer.TryWrite(evt);
            }
            return;
        }

        switch (frame.Kind)
        {
            case StreamJsonAgentReader.RunFrameKind.Task:
                _held.AddRange(events);
                break;
            case StreamJsonAgentReader.RunFrameKind.OwnActivity:
                _reader.NoteUnread(frame, line);
                _speaking = true;
                break;
            case StreamJsonAgentReader.RunFrameKind.Result:
                _reader.NoteUnread(frame, line);
                _speaking = false;
                break;
            default:
                if (!_sent) _held.AddRange(events);   // the CLI's start, before the first line, is the first turn's
                break;
        }
    }

    // ── a line and where it lands (all under the gate) ───────────────────────

    // The turn runs from here. What was held for it leads it, and its line goes out unless it went out as a word.
    private void Begin(TurnSink turn)
    {
        _reader.BeginTurn();
        foreach (var evt in _held)
        {
            turn.Watch.Carry(evt);   // seen before the line was written: shown, and no sign it was read
            turn.Events.Writer.TryWrite(evt);
        }

        _held = [];
        _sent = true;
        turn.Running = true;
        Volatile.Write(ref _current, turn);
        Put(turn);
    }

    private void Put(TurnSink turn)
    {
        if (turn.Line >= 0) return;
        turn.Line = _queued;
        Write(UserLine(turn.Prompt));
    }

    // The next word goes out only once the running turn's own line was taken up, so one line at most waits for an echo.
    private void Feed()
    {
        if (_current is { TakenUp: true } && _words.TryPeek(out var word)) Put(word);
    }

    // The CLI echoed a line: the running turn's own, or the word that is out, which it has then folded into the running turn.
    private void TakeUp(string? words)
    {
        if (_current is not { } turn) return;
        if (!turn.TakenUp)
        {
            if (!Echoes(words, turn.Prompt)) return;
        }
        else
        {
            if (!_words.TryPeek(out var word) || word.Line < 0 || !Echoes(words, word.Prompt)) return;
            _words.Dequeue();
            Fold(turn, word);
            turn = word;
        }

        turn.TakenUp = true;
        turn.Answered = true;
        Feed();
    }

    // One result is still to come and it is the word's: the earlier turn ends here with the words it had said and no final usage.
    private void Fold(TurnSink earlier, TurnSink word)
    {
        var said = _reader.FoldTurn();
        Terminate(earlier, CliAgentLoop.Stamp(
            new SessionEnded(ProviderVerdict.Ok, false, AgentRunSubtypes.Folded, SessionId, said, null), earlier.Watch));
        _reader.EndTurn();
        word.Running = true;
        Volatile.Write(ref _current, word);
    }

    // An echo that carries other words is no sign of the line that is out; one whose words cannot be read is told by its place alone.
    private static bool Echoes(string? words, string prompt) =>
        string.IsNullOrWhiteSpace(words) || string.Equals(Plain(words), Plain(prompt), StringComparison.Ordinal);

    private static string Plain(string words) => words.ReplaceLineEndings("\n").Trim();

    // A result ends the running turn, and a word still waiting is the next one: the CLI has its line, or gets it now.
    private void EndTurn(TurnSink turn, SessionEnded ended)
    {
        Terminate(turn, ended);
        Volatile.Write(ref _current, null);
        _reader.EndTurn();
        if (_stop is { } stop)
        {
            stop.TurnEnded = true;
            Settle();
        }

        if (_words.TryDequeue(out var word)) Begin(word);
    }

    private void Settle()
    {
        if (_stop is { Answered: true, TurnEnded: true }) _stop = null;
    }

    private static void Terminate(TurnSink turn, SessionEnded ended)
    {
        turn.Events.Writer.TryWrite(ended);
        turn.Events.Writer.TryComplete();
        turn.Ended.TrySetResult(ended);
    }

    private SessionEnded Fault(Exception ex)
    {
        if (Volatile.Read(ref _disposing) == 1) return DisposedEnd();
        if (_killReason is { } reason)
            return new SessionEnded(ProviderVerdict.Failed, true, AgentRunSubtypes.Over, SessionId, null, reason)
                { Failure = new AgentFailure(AgentFailureKind.Fatal, "run-killed") };
        if (CliFault.Classify(ex) is not { } fault)
            return new SessionEnded(ProviderVerdict.Failed, true, AgentRunSubtypes.Over, SessionId, null, "the run was cancelled.")
                { Failure = new AgentFailure(AgentFailureKind.Fatal, "run-cancelled") };
        return new SessionEnded(fault.Verdict, true, ex is ProcessTimeoutException ? "timeout" : null, SessionId, null, fault.Detail)
            { Failure = CliAgentLoop.FaultFailure(ex, fault.Verdict) };
    }

    private void Kill(string reason)
    {
        _killReason ??= reason;
        try
        {
            _kill.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // the run is already over
        }
    }

    // ── the window and the end ───────────────────────────────────────────────

    // The inactivity window counts while a sent turn runs and is held paused otherwise.
    private void Window()
    {
        lock (_windowGate)
        {
            if (Volatile.Read(ref _cause) is not null) return;
            var running = Volatile.Read(ref _current) is not null;
            if (running && _idleHold is not null)
            {
                _idleHold.Dispose();
                _idleHold = null;
            }
            else if (!running && _idleHold is null)
                _idleHold = _pause.Hold();
        }
    }

    private void Over(SessionEnded ended)
    {
        foreach (var path in _host.TempFiles) OwnerOnlyTempFile.TryDelete(path);   // the MCP document lives as long as the run
        lock (_gate)
        {
            if (_cause is not null) return;
            Volatile.Write(ref _cause, ended);
            _ended.TrySetResult(ended);   // before any turn's end: a host that has read one looks here before it sends again
            if (_current is { } open)
            {
                Terminate(open, KeptRuns.Cut(ended, open.Watch));
                Volatile.Write(ref _current, null);
            }

            while (_words.TryDequeue(out var word)) Terminate(word, KeptRuns.Cut(ended, word.Watch));
            _stop = null;
        }

        lock (_windowGate)
        {
            _idleHold?.Dispose();
            _idleHold = null;
        }

        _outbox.Writer.TryComplete();
        _woken.Writer.TryComplete();
        _opened.TrySetResult();
    }

    private Task<AgentRunTurn> Refused(string subtype, string why) => Task.FromResult(KeptRuns.Refused(subtype, why, SessionId));
}
