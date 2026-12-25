using System.Runtime.CompilerServices;
using System.Text.Json;
using Lyntai.Inference;
using Lyntai.Storage;
using Lyntai.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lyntai.Agents;

/// <summary>Keeps a <see cref="SessionContext"/> in the registered <see cref="IConversationStore"/> and lets any agent go on from it:
/// the same agent in its own conversation, another maker's in a new one, each told what it has not heard.
/// <para>A context is one thread of the store, under an id of the host's choosing; each entry is one event of it, written as it
/// happens, so another process finds everything up to a crash. The thread may hold the host's own events too: they are left alone.</para>
/// <para><b>One turn at a time on a context</b>, in whichever process: <see cref="Open"/> refuses a second one and says who is at work.
/// Entries of the host may be appended from anywhere at any moment.</para></summary>
public sealed class SessionContextLog
{
    /// <summary>The <see cref="ChatMessage.Kind"/> an entry is stored under: its words are the payload, the rest its metadata.</summary>
    public const string EntryKind = "session-context";

    /// <summary>The <see cref="ChatMessage.Kind"/> a turn's beginning and its end are stored under. No agent is told them.</summary>
    public const string TurnKind = "session-context-turn";

    /// <summary>The <see cref="SessionEnded.Subtype"/> of a turn <see cref="Open"/> refused because another one holds the work. Nothing of
    /// it was kept or sent; <see cref="SessionEnded.Diagnostic"/> says who is at work, as <see cref="HolderAsync"/> does.</summary>
    public const string HeldSubtype = "work-held";

    /// <summary>The <see cref="SessionEnded.Subtype"/> of a turn that let go of the work because somebody asked for it
    /// (<see cref="AskToHandOverAsync"/>).</summary>
    public const string HandedOverSubtype = "work-handed-over";

    /// <summary>The <see cref="ChatMessage.Kind"/> a request and its closing are stored under. No agent is told one before it is its turn.</summary>
    public const string RequestKind = "session-context-request";

    /// <summary>The <see cref="SessionEnded.Subtype"/> of a turn with no words of its own that found nothing to go on with, so no agent was
    /// asked: another turn may have done it since the host looked. It is said once the turn has let go of the work, and what was kept until
    /// then has been looked for, so nobody it refused is left waiting.</summary>
    public const string NothingLeftSubtype = "nothing-left";

    /// <summary>Who a step is by (<see cref="SessionContextEntry.By"/>) when the application found its end after the agent had gone.</summary>
    public const string TheApplication = "the application";

    /// <summary>What an agent is asked when the work goes on and nobody has said anything new.</summary>
    internal const string GoOn = "Nobody has asked for anything new. Go on with the work: what was asked and has no finished answer, then what is left to do. "
        + "Look before you repeat a step nobody knows the end of.";

    /// <summary>What an agent is asked when a request goes on that was begun and cut off.</summary>
    internal static string Finish(string words) =>
        $"This was asked before and begun, and no finished answer to it is recorded:\n{words}\n"
        + "Go on with it from where it stands. Do nothing again that is already done, and look before you repeat a step nobody knows the end of.";

    private static readonly TimeSpan Glance = TimeSpan.FromMilliseconds(500);   // how often a turn looks whether it is asked to hand over
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);        // the longest between two tries at a store that is away: somebody may be waiting for the work

    private readonly IConversationStore _store;
    private readonly SessionContextOptions _options;
    private readonly IServiceProvider? _services;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    /// <summary>A log over a store alone: it settles no step, serves no tool and cannot be asked to hand over, which take what
    /// <c>AddLyntai</c> registers.</summary>
    /// <param name="store">Where the contexts are kept.</param>
    /// <param name="options">The bounds; null = the defaults.</param>
    /// <exception cref="ArgumentOutOfRangeException">A bound is out of range.</exception>
    public SessionContextLog(IConversationStore store, SessionContextOptions? options = null) : this(store, options, null)
    {
    }

    // the services are asked when they are needed: a tool may itself need this log
    internal SessionContextLog(IConversationStore store, SessionContextOptions? options, IServiceProvider? services)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _options = options ?? new SessionContextOptions();
        _options.Validate();
        _services = services;
        _time = Service<TimeProvider>() ?? TimeProvider.System;
        _logger = Service<ILogger<SessionContextLog>>() ?? (ILogger)NullLogger.Instance;
    }

    private T? Service<T>() where T : class => _services?.GetService(typeof(T)) as T;

    /// <summary>The context as it now stands; empty when nothing was ever kept under this id. An entry with no stated time has the
    /// time it was stored, on this machine's clock. Where two processes replaced one entry at once, both replacements stand.</summary>
    /// <exception cref="FormatException">An entry was not written by this version or an earlier one.</exception>
    public async Task<SessionContext> ReadAsync(string contextId, CancellationToken ct = default) =>
        (await LoadAsync(contextId, ct).ConfigureAwait(false)).Context;

    /// <summary>Append one entry and return it with its id, which <see cref="SessionContextNote.Supersedes"/> of a later one names.</summary>
    /// <param name="contextId">Which context.</param>
    /// <param name="note">What to append. The log names the entry, so its <see cref="SessionContextNote.Id"/> stays null.</param>
    /// <param name="author">Who writes it.</param>
    /// <param name="ct">Cancellation.</param>
    /// <exception cref="ArgumentException">The note names its own id or breaks a rule of <see cref="SessionContext.Append"/>.</exception>
    public async Task<SessionContextEntry> AppendAsync(string contextId, SessionContextNote note,
        SessionContextAuthor author = SessionContextAuthor.Host, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(note);
        if (note.Id is not null) throw new ArgumentException("The log names its entries: leave the id null.", nameof(note));
        _ = (await ReadAsync(contextId, ct).ConfigureAwait(false)).Append(note, author);   // refused before it is stored
        return await StoreAsync(contextId, note, author, ct).ConfigureAwait(false);
    }

    /// <summary>Keep something that is asked for, at any moment and from any process: while an agent is at work too, which is not told of it.
    /// A turn of <see cref="Open"/> with no words asks it when it is next, so whoever keeps one opens such a turn, and where that is refused
    /// (<see cref="HeldSubtype"/>) the one at work does so once its own has ended.
    /// <para><b>A message that comes again is the same request.</b> With a <paramref name="reference"/> already kept here nothing is added, and
    /// the request is returned as far as it has got: a host that cannot tell whether it had kept a message keeps it again.</para></summary>
    /// <param name="contextId">Which context.</param>
    /// <param name="words">What is asked, as it was written.</param>
    /// <param name="by">Who asks, as the host names them; null = nobody in particular.</param>
    /// <param name="reference">The host's own name for the message, unique in the context, such as its id. Null = none, and then the same words
    /// twice are two requests.</param>
    /// <param name="ct">Cancellation.</param>
    /// <exception cref="ArgumentException">The words or the reference are blank, or the reference is that of a request with other words.</exception>
    public async Task<SessionContextRequest> AddRequestAsync(
        string contextId, string words, string? by = null, string? reference = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(words);
        if (reference is not null) ArgumentException.ThrowIfNullOrWhiteSpace(reference);
        if (reference is not null && await KeptAsync().ConfigureAwait(false) is { } known) return known;

        await EnsureThreadAsync(contextId, ct).ConfigureAwait(false);
        var stored = await _store.AppendMessageAsync(contextId, RequestKind, words, JsonExtract.WriteObject(writer =>
        {
            if (by is not null) writer.WriteString("by", by);
            if (reference is not null) writer.WriteString("reference", reference);
        }), ct).ConfigureAwait(false);
        // of two processes that keep one message at once, both read the same one as the first
        return reference is null ? NewRequest(stored, by, reference) : (await KeptAsync().ConfigureAwait(false))!;

        async Task<SessionContextRequest?> KeptAsync()
        {
            var kept = (await RequestsAsync(contextId, ct).ConfigureAwait(false)).FirstOrDefault(r => r.Reference == reference);
            return kept is null || kept.Text == words ? kept
                : throw new ArgumentException($"'{reference}' is already the reference of {kept.Id}, which has other words.", nameof(reference));
        }
    }

    /// <summary>Every request of this context, oldest first, the closed ones too: what waits, what was begun, and each answer.</summary>
    /// <exception cref="FormatException">An entry was not written by this version or an earlier one.</exception>
    public async Task<IReadOnlyList<SessionContextRequest>> RequestsAsync(string contextId, CancellationToken ct = default) =>
        (await LoadAsync(contextId, ct).ConfigureAwait(false)).Requests;

    /// <summary>Say that a request is over: its answer has reached whoever asked, or it is no longer wanted. Until then a host that starts
    /// again finds it (<see cref="LeftOffAsync"/>), so <b>hand the answer back first and close it afterwards</b>. A crash between the two hands
    /// it back once more, under the same <see cref="SessionContextRequest.Id"/>. Closing one twice is closing it once.
    /// <para>One that waits is then never asked. One that was begun is told to later agents as no longer wanted; a turn at work on it is not
    /// stopped.</para></summary>
    /// <param name="contextId">Which context.</param>
    /// <param name="requestId">The <see cref="SessionContextRequest.Id"/>.</param>
    /// <param name="by">Who says so, as the host names them.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The request, closed.</returns>
    /// <exception cref="KeyNotFoundException">The context has no such request.</exception>
    public async Task<SessionContextRequest> CloseRequestAsync(string contextId, string requestId, string? by = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(requestId);
        var thread = await LoadAsync(contextId, ct).ConfigureAwait(false);
        var request = thread.Requests.FirstOrDefault(r => r.Id == requestId)
            ?? throw new KeyNotFoundException($"Session context '{contextId}' has no request '{requestId}'.");
        if (request.State == SessionContextRequestState.Closed) return request;
        if (request.State == SessionContextRequestState.Begun)
            await StoreAsync(contextId, new(SessionContextKind.Work, $"(no longer wanted) {request.Text}")
            {
                By = by, Supersedes = thread.Context.Live.First(e => e.Kind == SessionContextKind.Work && e.Request == requestId).Id,
            }, SessionContextAuthor.Host, ct).ConfigureAwait(false);
        await _store.AppendMessageAsync(contextId, RequestKind, "closed", JsonExtract.WriteObject(writer =>
        {
            writer.WriteString("closes", requestId);
            if (by is not null) writer.WriteString("by", by);
        }), ct).ConfigureAwait(false);
        return request with { State = SessionContextRequestState.Closed };
    }

    /// <summary>Keep a turn that something else drives (a kept run, a tool loop of this process): the same events come out, each kept
    /// before it is handed on, and the turn is closed when they stop. The application's tools that run while it is read are kept as
    /// <see cref="Open"/> keeps them. Whether another turn runs on the context stays the caller's to know.</summary>
    /// <param name="contextId">Which context.</param>
    /// <param name="conversation">Whose turn it is.</param>
    /// <param name="events">The turn.</param>
    /// <param name="at">When it happened, for a turn that is kept afterwards, such as an old session a host has in a log of its own.
    /// Null = as it is kept.</param>
    /// <param name="ct">Cancellation. What already happened is still written.</param>
    public async IAsyncEnumerable<AgentStreamEvent> RecordAsync(string contextId, AgentConversationSource conversation,
        IAsyncEnumerable<AgentStreamEvent> events, DateTimeOffset? at = null, [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        ArgumentNullException.ThrowIfNull(events);
        var recorder = Recorder(contextId, conversation, await ReadAsync(contextId, ct).ConfigureAwait(false), at);
        try
        {
            await using var turn = events.GetAsyncEnumerator(ct);
            while (true)
            {
                ToolCallScope.Current = recorder;
                if (!await turn.MoveNextAsync().ConfigureAwait(false)) break;
                await recorder.AddAsync(turn.Current).ConfigureAwait(false);
                yield return turn.Current;
            }
        }
        finally
        {
            await recorder.QuietAsync().ConfigureAwait(false);
            await recorder.StopAsync().ConfigureAwait(false);
        }
    }

    /// <summary>A session that goes on with the work in this context, whoever did it before and in whichever process. For each turn it
    /// takes the work, asks the application's tools what became of the steps that were cut off (<see cref="SettleAsync"/>), keeps the
    /// host's words, hands the agent what it has not heard, keeps what the agent does as it happens, and lets go.
    /// <para><b>A turn with no words</b> (<see cref="AgentSessionOptions.Prompt"/> blank) takes what is next: what was cut off, then the oldest
    /// request that waits (<see cref="AddRequestAsync"/>), one a turn, then whatever else was left off. For what was left off the record says
    /// that the work was handed on, not that somebody asked. With nothing left no agent is asked (<see cref="NothingLeftSubtype"/>).</para>
    /// <para><b>What the agent is handed</b> is <see cref="ContextForm.Resume"/> where the conversation can go on, else
    /// <see cref="ContextForm.Prompt"/>. A conversation the agent no longer has is refused before anything is delivered, and the same turn
    /// then starts a new one; one that another process holds is the host's to decide, so its refusal stands. A
    /// <see cref="ContextForm.Seed"/> needs files in the agent's own home, so a host that has a writer renders it itself.</para>
    /// <para>Who goes on, and in which conversation, <see cref="AgentHandover.Decide"/> says beforehand from <see cref="ReadAsync"/>. A
    /// turn's <see cref="AgentSessionOptions.ResumeToken"/> stays null: the context holds it.</para></summary>
    /// <param name="contextId">Which context.</param>
    /// <param name="agent">Who goes on.</param>
    /// <param name="doorId">Through which of its doors; null = its first.</param>
    /// <param name="by">Who is asking, as the host names them; null = nobody in particular.</param>
    /// <param name="folder">A folder the agent can read, kept up to date with the whole context, one file a kind; null = no files, and what
    /// does not fit the first words is only counted. The library writes nowhere it was not told to.</param>
    /// <param name="rendering">How the context is put into words; null = <see cref="StandardContextRendering"/>.</param>
    /// <param name="toolsFor">The consumer whose tools of the application the agent is served for the turn, through the registered
    /// <see cref="IAgentToolServer"/>; null = none. Not served to a door that states <see cref="AgentAbilities.McpServers"/> unsupported:
    /// the HTTP door runs the registered tools itself.</param>
    /// <param name="takeOver">Take the work from a turn nobody here can tell about, one begun on another machine. One known to run is
    /// never taken from: ask it (<see cref="AskToHandOverAsync"/>). What it left open stays unknown, since it may still be at it.</param>
    /// <exception cref="KeyNotFoundException">The provider has no such door.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="toolsFor"/> is given and no <see cref="IAgentToolServer"/> is registered.</exception>
    public IAgentSession Open(string contextId, IAgentProvider agent, string? doorId = null, string? by = null, string? folder = null,
        IContextRendering? rendering = null, string? toolsFor = null, bool takeOver = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contextId);
        ArgumentNullException.ThrowIfNull(agent);
        var provider = agent.Describe();
        var door = doorId ?? provider.Doors[0].Id;
        var server = toolsFor is null ? null : Service<IAgentToolServer>()
            ?? throw new InvalidOperationException("No tool server is registered to serve the application's tools with: call AddMcpToolHost().");
        if (provider.Doors.FirstOrDefault(d => d.Id == door)?.SupportFor(AgentAbilities.McpServers) == AgentSupport.Unsupported) server = null;
        return new Session(this, contextId, agent.Open(door), new AgentConversationSource(provider.Id, door), by,
            folder is null ? null : Path.GetFullPath(folder), rendering ?? new StandardContextRendering(provider, _options),
            server is null ? null : ct => server.ServeAsync(toolsFor!, ct), takeOver);
    }

    private sealed class Session(SessionContextLog log, string contextId, IAgentSession inner, AgentConversationSource door, string? by, string? folder,
        IContextRendering rendering, Func<CancellationToken, Task<ServedTools>>? serve, bool takeOver) : IAgentSession
    {
        public async IAsyncEnumerable<AgentStreamEvent> StreamAsync(
            AgentSessionOptions options, [EnumeratorCancellation] CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(options);
            if (options.ResumeToken is not null)
                throw new ArgumentException("The session context says which conversation goes on: leave ResumeToken null.", nameof(options));
            var goOn = string.IsNullOrWhiteSpace(options.Prompt);
            if (goOn && await log.LoadAsync(contextId, ct).ConfigureAwait(false) is { Context.Count: 0, Requests.Count: 0 })
                throw new ArgumentException($"Nothing was kept under '{contextId}', so there is nothing to go on with: say what to do.", nameof(options));

            while (true)
            {
                var nothingLeft = false;
                await foreach (var e in TurnAsync(options, goOn, ct).ConfigureAwait(false))
                {
                    if (ReferenceEquals(e, NothingLeft)) nothingLeft = true;
                    else yield return e;
                }
                if (!nothingLeft) yield break;

                // this turn held the work to find that out, so whoever kept a request meanwhile was refused and will not come back
                if ((await log.LoadAsync(contextId, ct).ConfigureAwait(false)).NothingLeft)
                {
                    yield return NothingLeft;
                    yield break;
                }
            }
        }

        private async IAsyncEnumerable<AgentStreamEvent> TurnAsync(AgentSessionOptions options, bool goOn, [EnumeratorCancellation] CancellationToken ct)
        {
            var conversation = door with { Account = options.Account?.Name };
            var (mine, holder) = await log.TakeAsync(contextId, conversation, by, takeOver, ct).ConfigureAwait(false);
            if (mine is null)
            {
                yield return Refused(holder!);
                yield break;
            }

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            using var over = new CancellationTokenSource();
            SessionContextRecorder? recorder = null;
            ServedTools? served = null;
            var asked = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var watching = Task.CompletedTask;
            try
            {
                await log.SettleCoreAsync(contextId, ct).ConfigureAwait(false);

                SessionContextRequest? next = null;
                if (goOn)
                {
                    // read while the work is held, so what another turn has done since the host looked is not done again
                    var stands = await log.LoadAsync(contextId, ct).ConfigureAwait(false);
                    next = stands.Next;
                    if (stands.NothingLeft)
                    {
                        yield return NothingLeft;
                        yield break;
                    }
                }
                var (note, words) = next switch
                {
                    { State: SessionContextRequestState.Waiting } => (new SessionContextNote(SessionContextKind.Work, next.Text)
                        { By = next.By, Reference = next.Reference, At = next.At }, next.Text),
                    null when !goOn => (new SessionContextNote(SessionContextKind.Work, options.Prompt) { By = by }, options.Prompt),
                    _ => (new SessionContextNote(SessionContextKind.Standing, $"(handed to {conversation.ProviderId} to go on with; nothing new was asked)")
                        { By = by }, next is null ? GoOn : Finish(next.Text)),
                };

                // the request first and then the read, so whatever another process wrote is either told now or counted as untold
                var request = await log.StoreAsync(contextId, note with { Conversation = conversation, Request = next?.Id }, SessionContextAuthor.Host, ct).ConfigureAwait(false);
                var context = (await log.ReadAsync(contextId, ct).ConfigureAwait(false)).Before(request.Id);
                recorder = log.Recorder(contextId, conversation, context, at: null, next?.Id);

                var turn = options with { Prompt = words };
                if (serve is not null)
                {
                    ToolCallScope.Current = recorder;   // the server's requests run in the context it is started in
                    served = await serve(ct).ConfigureAwait(false);
                    turn = turn with { McpServers = [.. turn.McpServers, .. served.Servers] };
                }
                watching = WatchAsync(recorder);

                var told = Render(ContextForm.Resume) ?? Fresh();
                for (var again = true; again;)
                {
                    again = false;
                    await using var events = inner.StreamAsync(await PlaceAsync(told).ConfigureAwait(false), stop.Token).GetAsyncEnumerator(stop.Token);
                    while (true)
                    {
                        ToolCallScope.Current = recorder;
                        try
                        {
                            if (!await events.MoveNextAsync().ConfigureAwait(false)) break;
                        }
                        catch (OperationCanceledException) when (stop.IsCancellationRequested && !ct.IsCancellationRequested)
                        {
                            break;
                        }

                        var e = events.Current;
                        if (told.Form == ContextForm.Resume && e is SessionEnded
                            { Failure: { Kind: AgentFailureKind.Fatal, Delivery: AgentDelivery.NeverSent, Conflict: AgentConflict.None } })
                        {
                            // nothing was delivered, so the same words go out once, in a new conversation
                            (told, again) = (Fresh(), true);
                            break;
                        }
                        if (stop.IsCancellationRequested && e is SessionEnded { IsError: true }) break;   // the end of being stopped, told below
                        await recorder.AddAsync(e).ConfigureAwait(false);
                        yield return e;
                        if (asked.Task.IsCompleted && !recorder.InAStep) await stop.CancelAsync().ConfigureAwait(false);
                    }
                }

                if (stop.IsCancellationRequested && !ct.IsCancellationRequested && !recorder.Ended)
                {
                    var who = await asked.Task.ConfigureAwait(false);
                    await recorder.StopAsync($"(handed over, as {who ?? "somebody"} asked)").ConfigureAwait(false);
                    yield return new SessionEnded(ProviderVerdict.Failed, true, HandedOverSubtype, null, null, $"The work was handed over, as {who ?? "somebody"} asked.")
                    {
                        Failure = new AgentFailure(AgentFailureKind.Fatal, "session-context") { Delivery = AgentDelivery.Uncertain },
                    };
                }

                ContextRendered? Render(ContextForm form) =>
                    rendering.Render(context, new ContextRenderRequest(form, conversation.DoorId) { Account = conversation.Account, Folder = folder }).Rendered;

                ContextRendered Fresh() => Render(ContextForm.Prompt)
                    ?? throw new InvalidOperationException($"The rendering of '{conversation.ProviderId}' makes no first words for its door '{conversation.DoorId}'.");

                async Task<AgentSessionOptions> PlaceAsync(ContextRendered rendered)
                {
                    if (folder is not null)
                        foreach (var file in rendered.Files)
                        {
                            Directory.CreateDirectory(folder);
                            await File.WriteAllTextAsync(Path.Combine(folder, file.Name), file.Text, ct).ConfigureAwait(false);
                        }
                    return rendered.Apply(turn);
                }
            }
            finally
            {
                try
                {
                    await over.CancelAsync().ConfigureAwait(false);
                    await watching.ConfigureAwait(false);
                    if (asked.Task.IsCompleted) await log.Service<IKeyValueStore>()!.DeleteAsync(AskedKey(mine), CancellationToken.None).ConfigureAwait(false);
                    if (served is not null) await served.DisposeAsync().ConfigureAwait(false);   // its calls are cancelled with it
                    if (recorder is not null)
                    {
                        // a tool of the application's that still runs may yet do its work, so nobody goes on before it has returned
                        await recorder.QuietAsync().ConfigureAwait(false);
                        await recorder.StopAsync().ConfigureAwait(false);
                    }
                }
                finally
                {
                    await log.LetGoAsync(contextId, mine).ConfigureAwait(false);
                }
            }

            async Task WatchAsync(SessionContextRecorder recorder)
            {
                if (log.Service<IKeyValueStore>() is not { } keys) return;
                var away = false;
                try
                {
                    while (true)
                    {
                        await Task.Delay(Glance, log._time, over.Token).ConfigureAwait(false);
                        string? who;
                        try
                        {
                            who = await keys.GetAsync(AskedKey(mine), over.Token).ConfigureAwait(false);
                            away = false;
                        }
                        catch (Exception ex) when (!over.IsCancellationRequested)
                        {
                            // a database that is started again comes back, and whoever asks waits meanwhile
                            if (!away) log._logger.LogWarning(ex, "a turn on '{Context}' cannot be asked to hand over until its store answers again", contextId);
                            away = true;
                            continue;
                        }
                        if (who is null) continue;
                        asked.SetResult(who.Length == 0 ? null : who);
                        if (!recorder.InAStep) await stop.CancelAsync().ConfigureAwait(false);   // else once the step has answered
                        return;
                    }
                }
                catch (OperationCanceledException)
                {
                    // the turn is over
                }
                catch (Exception ex)
                {
                    log._logger.LogWarning(ex, "a turn on '{Context}' can no longer be asked to hand over", contextId);
                }
            }
        }
    }

    private static SessionEnded Refused(SessionContextTurn holder) => NotSent(HeldSubtype,
        $"{holder.Agent.ProviderId} is at work on it{(holder.By is null ? "" : $" for {holder.By}")} since {holder.Since.ToLocalTime():yyyy-MM-dd HH:mm}, in process {holder.ProcessId} on {holder.Machine}"
        + (holder.State == SessionContextTurnState.Running ? "." : ", and nobody here can tell whether that still runs."));

    private static readonly SessionEnded NothingLeft = NotSent(NothingLeftSubtype, "Nothing is left to go on with, so no agent was asked.");

    private static SessionEnded NotSent(string subtype, string why) => new(ProviderVerdict.Unsupported, true, subtype, null, null, why)
    {
        Failure = new AgentFailure(AgentFailureKind.Fatal, "session-context") { Delivery = AgentDelivery.NeverSent },
    };

    /// <summary>The turn at work on this context, in whichever process; null when none is, so the next one may go on. A turn whose
    /// process is gone holds nothing. One of another machine is <see cref="SessionContextTurnState.Unknown"/>.</summary>
    public async Task<SessionContextTurn?> HolderAsync(string contextId, CancellationToken ct = default) =>
        (await LoadAsync(contextId, ct).ConfigureAwait(false)).Holder;

    /// <summary>Ask whoever is at work on this context to hand it over, and wait until it has. The turn stops once no tool is running, so
    /// it leaves no step in doubt; its own host sees it end as <see cref="HandedOverSubtype"/>. Returns at once when nobody is at work.
    /// <para>How long to wait is the caller's: cancelling <paramref name="ct"/> takes the request back, unless the turn has already heard
    /// it. A turn whose machine is gone never answers, and then <see cref="Open"/> with <c>takeOver</c> is a decision to make.</para></summary>
    /// <param name="contextId">Which context.</param>
    /// <param name="by">Who asks, as the host names them; the record and the other host are told.</param>
    /// <param name="ct">Ends the wait.</param>
    /// <exception cref="InvalidOperationException">No <see cref="IKeyValueStore"/> is registered to ask through.</exception>
    public async Task AskToHandOverAsync(string contextId, string? by = null, CancellationToken ct = default)
    {
        var keys = Service<IKeyValueStore>() ?? throw new InvalidOperationException(
            "A turn is asked to hand over through the key-value store, and none is registered: every storage backend of Lyntai brings one.");
        string? asked = null;
        try
        {
            while (await HolderAsync(contextId, ct).ConfigureAwait(false) is { } holder)
            {
                if (asked != holder.Id)
                {
                    if (asked is not null) await keys.DeleteAsync(AskedKey(asked), ct).ConfigureAwait(false);
                    asked = holder.Id;
                    await keys.SetAsync(AskedKey(asked), by ?? "", ct).ConfigureAwait(false);
                }
                await Task.Delay(Glance, _time, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            if (asked is not null) await keys.DeleteAsync(AskedKey(asked), CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>Ask the application's own tools what became of the steps that were cut off, and keep what they say: each
    /// <see cref="IRecoverableTool"/> is asked about its own calls. One that was done gets its answer, one that was not is said not to
    /// have been, and one nobody can tell about stays unknown. <see cref="Open"/> does this at the start of every turn; call it before a
    /// turn of your own (<see cref="RecordAsync"/>). While a turn holds the context nothing is asked, since its steps are still running.</summary>
    /// <param name="contextId">Which context.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The context as it stands afterwards.</returns>
    public async Task<SessionContext> SettleAsync(string contextId, CancellationToken ct = default)
    {
        var thread = await LoadAsync(contextId, ct).ConfigureAwait(false);
        if (thread.Holder is not null) return thread.Context;
        await SettleCoreAsync(contextId, ct).ConfigureAwait(false);
        return await ReadAsync(contextId, ct).ConfigureAwait(false);
    }

    private async Task SettleCoreAsync(string contextId, CancellationToken ct)
    {
        var thread = await LoadAsync(contextId, ct).ConfigureAwait(false);
        foreach (var step in thread.Context.Live)
        {
            if (step is not { Kind: SessionContextKind.Step, Unfinished: true, Tool: { } name } || thread.MayStillRun(step)) continue;
            if (Service<IToolRegistry>()?.Find(name) is not IRecoverableTool tool) continue;
            var fate = ToolCallFate.Unknown;
            try
            {
                fate = await tool.FindOutAsync(CallOf(contextId, step), ct).ConfigureAwait(false) ?? ToolCallFate.Unknown;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "tool {Tool} could not say what became of a call; it stays unknown", name);
            }
            if (fate.WasDone is not { } done) continue;
            var words = done ? StepWords.Answer(fate.Answer!, failed: false, _options.StepCharacters) : "not done: nothing of it happened";
            await StoreAsync(contextId, new(SessionContextKind.Step, $"{step.Text} -> {words}")
            {
                Subject = step.Subject, Tool = name, Reference = step.Reference, Supersedes = step.Id, By = TheApplication,   // of no conversation: none has heard it
            }, SessionContextAuthor.Agent, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Every piece of work with something left off or a request that is not closed, newest first: what an application shows when it
    /// starts again. Each context is read as it is reached, so take as many as you need and stop; threads of the store that hold no context are passed over.</summary>
    /// <param name="ct">Cancellation.</param>
    public async IAsyncEnumerable<SessionContextLeftOff> LeftOffAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        ChatThread? last = null;
        while (await _store.ListThreadsAsync(100, last, ct).ConfigureAwait(false) is { Count: > 0 } page)
        {
            foreach (var thread in page)
            {
                var loaded = await LoadAsync(thread.Id, ct).ConfigureAwait(false);
                var open = loaded.Requests.Where(r => r.State != SessionContextRequestState.Closed).ToList();
                if (loaded.Holder is not null || loaded.Context.LeftOff.Count > 0 || open.Count > 0)
                    yield return new(thread.Id, loaded.Context, loaded.Holder) { Requests = open };
            }
            last = page[^1];
        }
    }

    // the last words of a turn carry the request it was for, so the one write that keeps an answer also says what it answers
    private SessionContextRecorder Recorder(string contextId, AgentConversationSource conversation, SessionContext before, DateTimeOffset? at, string? request = null) =>
        new(contextId, conversation, before, _options.StepCharacters, note => StoreAsync(contextId,
            note.Kind == SessionContextKind.Standing ? note with { Request = request } : note, SessionContextAuthor.Agent, CancellationToken.None), at);

    internal static RecordedToolCall CallOf(string contextId, SessionContextEntry step) =>
        new($"{contextId}/{step.Id}", step.Tool!, step.Arguments, step.At ?? DateTimeOffset.UtcNow);

    // ── who is at work ──────────────────────────────────────────────────────────────────────────────

    private sealed class Turn(long begun, TurnProcess process, SessionContextTurn who)
    {
        // looked up for a turn with no end alone: any other is over, whatever became of its process
        private readonly Lazy<SessionContextTurnState?> _state = new(() => process.State(who.Id));

        public string Id => who.Id;
        public long Begun => begun;
        public SessionContextTurn Who => who with { State = _state.Value ?? SessionContextTurnState.Unknown };
        public long? Over { get; set; }

        /// <summary>It was taken from while nobody could tell whether it still ran.</summary>
        public bool TakenFrom { get; set; }

        public bool Holds => Over is null && _state.Value is not null;
    }

    private sealed record Thread(SessionContext Context, IReadOnlyList<Turn> Turns, IReadOnlyList<SessionContextRequest> Requests)
    {
        public SessionContextTurn? Holder => Turns.FirstOrDefault(t => t.Holds)?.Who;

        /// <summary>The request a turn with no words is for: one that was cut off, else the oldest that waits. Null when there is neither, or
        /// when the last thing an agent was asked was no request and has no finished answer: that comes first.</summary>
        public SessionContextRequest? Next =>
            Requests.FirstOrDefault(r => r.State == SessionContextRequestState.Begun)
            ?? (Context.Entries.LastOrDefault(e => e is { Kind: SessionContextKind.Work, Conversation: not null }) is { } asked
                && !Context.IsSuperseded(asked.Id) && Context.NoFinishedAnswer(asked)
                ? null : Requests.FirstOrDefault(r => r.State == SessionContextRequestState.Waiting));

        /// <summary>A turn with no words has nothing to go on with.</summary>
        public bool NothingLeft => Next is null && Context.LeftOff.Count == 0;

        public bool MayStillRun(SessionContextEntry step) => Turns.Any(t => t.TakenFrom && t.Begun < Number(step) && Number(step) < t.Over);

        public static long Number(SessionContextEntry entry) => long.Parse(entry.Id.AsSpan(1), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string AskedKey(string turnId) => $"lyntai:session-context:asked:{turnId}";

    /// <summary>Begin a turn, or say who holds the work. The store numbers what is appended to a thread, so of two that begin at once each
    /// sees which was first, and the later one lets go.</summary>
    private async Task<(string? Mine, SessionContextTurn? Holder)> TakeAsync(
        string contextId, AgentConversationSource conversation, string? by, bool takeOver, CancellationToken ct)
    {
        var before = await LoadAsync(contextId, ct).ConfigureAwait(false);
        // what may be taken from is settled here: a turn that begins from now on is another one's, whatever machine it is on
        var takenFrom = before.Turns.Where(t => takeOver && t.Holds && t.Who.State == SessionContextTurnState.Unknown).Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        if (before.Turns.FirstOrDefault(t => t.Holds && !takenFrom.Contains(t.Id)) is { } first) return (null, first.Who);

        var mine = Guid.NewGuid().ToString("N");
        TurnProcess.Hold(mine);
        try
        {
            var here = TurnProcess.Current;
            var begun = await StoreTurnAsync(contextId, "begun", writer =>
            {
                writer.WriteString("turn", mine);
                writer.WriteString("provider", conversation.ProviderId);
                writer.WriteString("door", conversation.DoorId);
                if (conversation.Account is { } account) writer.WriteString("account", account);
                if (by is not null) writer.WriteString("by", by);
                writer.WriteString("machine", here.Machine);
                writer.WriteString("space", here.Space);
                writer.WriteNumber("process", here.Id);
                if (here.Name is { } name) writer.WriteString("name", name);
                if (here.Started is { } started) writer.WriteString("started", started);
            }, ct).ConfigureAwait(false);

            var thread = await LoadAsync(contextId, ct).ConfigureAwait(false);
            var open = thread.Turns.Where(t => t.Begun < begun && t.Over is null).ToList();
            if (open.FirstOrDefault(t => t.Holds && !takenFrom.Contains(t.Id)) is { } sooner)
            {
                await LetGoAsync(contextId, mine).ConfigureAwait(false);
                return (null, sooner.Who);
            }
            foreach (var left in open) await CloseAsync(contextId, thread, left, ct).ConfigureAwait(false);
            return (mine, null);
        }
        catch
        {
            await LetGoAsync(contextId, mine).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Close a turn that never closed itself, and say so in the record where it had got as far as asking its agent.</summary>
    private async Task CloseAsync(string contextId, Thread thread, Turn left, CancellationToken ct)
    {
        var taken = left.Holds;
        var next = thread.Turns.Where(t => t.Begun > left.Begun).Select(t => t.Begun).DefaultIfEmpty(long.MaxValue).Min();
        var its = thread.Context.Entries.Where(e => e.Conversation is not null && Thread.Number(e) > left.Begun && Thread.Number(e) < next).ToList();
        if (its.Count > 0 && !its.Any(e => e is { Kind: SessionContextKind.Standing, Author: SessionContextAuthor.Agent }))
            await StoreAsync(contextId, new(SessionContextKind.Standing, taken
                    ? "(taken over while nobody could tell whether it still ran)" : "(the process that ran this turn was gone before the turn ended)")
                {
                    Conversation = its[^1].Conversation, Unfinished = true,
                }, SessionContextAuthor.Agent, ct).ConfigureAwait(false);
        await StoreTurnAsync(contextId, "over", writer =>
        {
            writer.WriteString("turn", left.Id);
            if (taken) writer.WriteBoolean("takenFrom", true);
        }, ct).ConfigureAwait(false);
    }

    private async Task LetGoAsync(string contextId, string turnId)
    {
        Task SayAsync() => StoreTurnAsync(contextId, "over", writer => writer.WriteString("turn", turnId), CancellationToken.None);
        try
        {
            await SayAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // this process no longer runs it, which is what the next turn here goes by; elsewhere it reads as running until that is said
            _logger.LogError(ex, "the end of a turn on '{Context}' could not be written down, and is tried again", contextId);
            _ = SayLaterAsync();
        }
        finally
        {
            TurnProcess.LetGo(turnId);
        }

        // for as long as this process lives, which is as long as another one would wait for it
        async Task SayLaterAsync()
        {
            for (var wait = Glance; ; wait = wait * 2 < Patience ? wait * 2 : Patience)
            {
                await Task.Delay(wait, _time).ConfigureAwait(false);
                try
                {
                    if (await _store.GetThreadAsync(contextId).ConfigureAwait(false) is not null) await SayAsync().ConfigureAwait(false);   // one deleted since stays deleted
                    return;
                }
                catch (ObjectDisposedException)
                {
                    return;   // the application has closed its store
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "the end of a turn on '{Context}' still cannot be written down", contextId);
                }
            }
        }
    }

    private async Task<long> StoreTurnAsync(string contextId, string what, Action<Utf8JsonWriter> members, CancellationToken ct)
    {
        await EnsureThreadAsync(contextId, ct).ConfigureAwait(false);
        return (await _store.AppendMessageAsync(contextId, TurnKind, what, JsonExtract.WriteObject(members), ct).ConfigureAwait(false)).Seq;
    }

    // ── the thread ──────────────────────────────────────────────────────────────────────────────────

    private async Task<Thread> LoadAsync(string contextId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contextId);
        var context = new SessionContext.Builder(SessionContext.Empty);
        var turns = new List<Turn>();
        var requests = new List<SessionContextRequest>();
        var closed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var message in await _store.GetMessagesAsync(contextId, ct).ConfigureAwait(false))
        {
            if (message.Kind == TurnKind) ReadTurn(message, turns);
            if (message.Kind == RequestKind) ReadRequest(message, requests, closed);
            if (message.Kind != EntryKind) continue;
            var (note, author) = Read(message);
            // the append that lost a race was valid when it was written, so it is kept and replaces nothing
            if (note.Supersedes is { } old && !context.CanSupersede(old, note.Kind)) note = note with { Supersedes = null };
            context.Append(note, author);
        }
        var built = context.Build();
        return new Thread(built, turns, AsTheyStand(requests, closed, built));
    }

    private static void ReadRequest(ChatMessage message, List<SessionContextRequest> requests, HashSet<string> closed) => Parse(message, root =>
    {
        if (root.TryGetProperty("closes", out var id)) return closed.Add(id.GetString()!);
        var reference = JsonExtract.StringProperty(root, "reference");
        // the first with a reference is the request, whoever else kept the message at the same moment
        if (reference is null || !requests.Exists(r => r.Reference == reference)) requests.Add(NewRequest(message, JsonExtract.StringProperty(root, "by"), reference));
        return true;
    });

    private static SessionContextRequest NewRequest(ChatMessage message, string? by, string? reference) =>
        new($"r{message.Seq}", message.Payload, by, reference, message.CreatedAt.ToLocalTime(), SessionContextRequestState.Waiting, null);

    /// <summary>Each request as far as the record says it has got. Nothing else is kept of that, so the last words of the turn that
    /// answered it, one write, are also what says so.</summary>
    private static List<SessionContextRequest> AsTheyStand(List<SessionContextRequest> requests, HashSet<string> closed, SessionContext context)
    {
        if (requests.Count == 0) return requests;
        var asked = new Dictionary<string, string>(StringComparer.Ordinal);
        var answers = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in context.Entries)
        {
            if (entry.Request is not { } id) continue;
            if (entry.Kind == SessionContextKind.Work) asked[id] = entry.Id;
            if (SessionContext.GoodEnd(entry)) answers.TryAdd(id, entry.Text);
        }
        return [.. requests.Select(r => r with
        {
            Answer = answers.GetValueOrDefault(r.Id),
            State = closed.Contains(r.Id) ? SessionContextRequestState.Closed
                : answers.ContainsKey(r.Id) ? SessionContextRequestState.Answered
                : !asked.TryGetValue(r.Id, out var words) ? SessionContextRequestState.Waiting
                : context.IsSuperseded(words) ? SessionContextRequestState.Closed   // somebody replaced it, which closes what was left off
                : SessionContextRequestState.Begun,
        })];
    }

    private static void ReadTurn(ChatMessage message, List<Turn> turns) => Parse(message, root =>
    {
        var id = root.GetProperty("turn").GetString()!;
        if (message.Payload == "over")
        {
            if (turns.Find(t => t.Id == id && t.Over is null) is { } ended)
                (ended.Over, ended.TakenFrom) = (message.Seq, root.TryGetProperty("takenFrom", out _));
            return true;
        }
        string? Text(string name) => root.TryGetProperty(name, out var value) ? value.GetString() : null;
        var process = new TurnProcess(Text("machine")!, Text("space")!, root.GetProperty("process").GetInt32(), Text("name"), Text("started"));
        turns.Add(new Turn(message.Seq, process, new SessionContextTurn(id, new AgentConversationSource(Text("provider")!, Text("door")!, Text("account")),
            Text("by"), message.CreatedAt, process.Machine, process.Id, SessionContextTurnState.Unknown)));
        return true;
    });

    private async Task EnsureThreadAsync(string contextId, CancellationToken ct)
    {
        if (await _store.GetThreadAsync(contextId, ct).ConfigureAwait(false) is not null) return;
        try
        {
            await _store.CreateThreadAsync(contextId, ct: ct).ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // another process made it first; if it did not, the append that follows says what is wrong
        }
    }

    private async Task<SessionContextEntry> StoreAsync(string contextId, SessionContextNote note, SessionContextAuthor author, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(note.Text)) throw new ArgumentException("An entry's text is blank.", nameof(note));
        await EnsureThreadAsync(contextId, ct).ConfigureAwait(false);
        var stored = await _store.AppendMessageAsync(contextId, EntryKind, note.Text, Write(note, author), ct).ConfigureAwait(false);
        var (kept, _) = Read(stored);
        return SessionContext.Entry(kept.Id!, kept, author);
    }

    private static string Write(SessionContextNote note, SessionContextAuthor author) => JsonExtract.WriteObject(writer =>
    {
        writer.WriteString("kind", note.Kind.ToString());
        writer.WriteString("author", author.ToString());
        Optional("subject", note.Subject);
        Optional("supersedes", note.Supersedes);
        Optional("by", note.By);
        if (note.At is { } at) writer.WriteString("at", at);
        Optional("reference", note.Reference);
        if (note.Unfinished) writer.WriteBoolean("unfinished", true);
        Optional("tool", note.Tool);
        Optional("arguments", note.Arguments);
        Optional("request", note.Request);
        if (note.Conversation is not { } c) return;
        writer.WriteString("provider", c.ProviderId);
        writer.WriteString("door", c.DoorId);
        Optional("account", c.Account);
        Optional("session", c.SessionId);

        void Optional(string name, string? value)
        {
            if (value is not null) writer.WriteString(name, value);
        }
    });

    // the store numbers the events of a thread and never one twice, so the number names the entry whoever wrote it
    private static (SessionContextNote Note, SessionContextAuthor Author) Read(ChatMessage message) => Parse(message, root =>
    {
        string? Text(string name) => root.TryGetProperty(name, out var value) ? value.GetString() : null;
        return (new SessionContextNote(Enum.Parse<SessionContextKind>(Text("kind")!), message.Payload)
        {
            Id = $"e{message.Seq}", Subject = Text("subject"), Supersedes = Text("supersedes"), By = Text("by"),
            At = root.TryGetProperty("at", out var at) ? at.GetDateTimeOffset() : message.CreatedAt.ToLocalTime(),   // the day it was for whoever wrote it
            Reference = Text("reference"), Unfinished = root.TryGetProperty("unfinished", out _), Tool = Text("tool"), Arguments = Text("arguments"),
            Request = Text("request"),
            Conversation = Text("provider") is { } provider
                ? new AgentConversationSource(provider, Text("door")!, Text("account")) { SessionId = Text("session") } : null,
        }, Enum.Parse<SessionContextAuthor>(Text("author")!));
    });

    private static T Parse<T>(ChatMessage message, Func<JsonElement, T> read)
    {
        try
        {
            using var doc = JsonDocument.Parse(message.Metadata ?? "");
            return read(doc.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException or FormatException or KeyNotFoundException)
        {
            throw new FormatException($"Entry {message.Seq} of session context '{message.ThreadId}' cannot be read: {ex.Message}", ex);
        }
    }
}
