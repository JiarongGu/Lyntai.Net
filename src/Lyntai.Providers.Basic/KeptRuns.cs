using System.Threading.Channels;
using Lyntai.Agents;
using Lyntai.Inference;

namespace Lyntai.Providers.Basic;

/// <summary>What every door's kept run shares: the refusals a provider makes before a spawn, a refusal as a turn, the end a run's own
/// end gives a turn still open, and the run that never started.</summary>
internal static class KeptRuns
{
    // a timer's due time is a uint of milliseconds (about 49.7 days)
    private static readonly TimeSpan MaxWokenTurnQuiet = TimeSpan.FromDays(49);

    /// <summary>What a host set for the run, refused before anything is spawned, whichever door opens it.</summary>
    /// <exception cref="ArgumentException">A woken turn's quiet that is not positive, or longer than a timer counts.</exception>
    public static void Check(AgentRunOptions run)
    {
        if (run.WokenTurnQuiet is { } quiet && quiet <= TimeSpan.Zero)
            throw new ArgumentException("A woken turn's quiet is a span of silence, so it must be positive.", nameof(run));
        if (run.WokenTurnQuiet > MaxWokenTurnQuiet)
            throw new ArgumentException("A woken turn's quiet is counted by a timer, which holds at most 49 days.", nameof(run));
    }

    /// <summary>The refusals <see cref="AgentProvider"/> makes of a turn, made of a run's open: an account of another provider, or an
    /// option the door states <see cref="AgentSupport.Unsupported"/>. Null when the door may open; nothing is spawned for either.</summary>
    /// <exception cref="KeyNotFoundException">The provider has no such door.</exception>
    public static SessionEnded? Admit(AgentProviderDescriptor descriptor, string doorId, AgentSessionOptions options)
    {
        ArgumentNullException.ThrowIfNull(doorId);
        ArgumentNullException.ThrowIfNull(options);
        var door = descriptor.Doors.FirstOrDefault(d => string.Equals(d.Id, doorId, StringComparison.Ordinal))
            ?? throw new KeyNotFoundException(
                $"Agent provider '{descriptor.Id}' has no door '{doorId}'. Doors: {string.Join(", ", descriptor.Doors.Select(d => d.Id))}.");

        if (options.Account is { } account
            && !string.Equals(account.Provider, descriptor.Id, StringComparison.Ordinal)
            && !string.Equals(account.Provider, descriptor.Agent, StringComparison.Ordinal))
            return CliAgentLoop.Refused(AgentProvider.AccountRefusedSubtype,
                $"account '{account.Name}' belongs to '{account.Provider}', not to provider '{descriptor.Id}'"
                + (descriptor.Agent is null ? "" : $" or its agent '{descriptor.Agent}'"));

        return Unhonourable(door, options);
    }

    /// <summary>The second of <see cref="Admit"/>'s refusals alone, for an open that names no provider: an option the door states
    /// <see cref="AgentSupport.Unsupported"/>.</summary>
    public static SessionEnded? Unhonourable(AgentDoor door, AgentSessionOptions options)
    {
        var refused = door.Unhonourable(options);
        return refused.Count > 0
            ? CliAgentLoop.Refused(AgentProvider.OptionRefusedSubtype, $"door '{door.Id}' cannot honour: {string.Join(", ", refused)}")
            : null;
    }

    /// <summary>A <see cref="IAgentRun.SendAsync(AgentPrompt, CancellationToken)"/> the run refused, as the turn <see cref="IAgentRun"/> promises: one
    /// <see cref="SessionEnded"/>, <see cref="ProviderVerdict.Unsupported"/>, never sent.</summary>
    public static AgentRunTurn Refused(string subtype, string why, string? sessionId) =>
        RefusedTurn(new SessionEnded(ProviderVerdict.Unsupported, true, subtype, sessionId, null, why)
        {
            Failure = new AgentFailure(AgentFailureKind.Fatal, "refused-by-run") { Delivery = AgentDelivery.NeverSent },
        });

    /// <summary>A prompt to a run that is over, refused with why the run ended: a host that only sends still learns that the account
    /// must sign in, and not that something was fatal.</summary>
    public static AgentRunTurn Over(SessionEnded cause, string? sessionId) =>
        RefusedTurn(new SessionEnded(ProviderVerdict.Unsupported, true, AgentRunSubtypes.Over, sessionId, null,
            string.IsNullOrEmpty(cause.Diagnostic) ? "the run is over." : "the run is over: " + cause.Diagnostic)
        {
            Failure = (cause.Failure ?? new AgentFailure(AgentFailureKind.Fatal, "refused-by-run")) with { Delivery = AgentDelivery.NeverSent },
        });

    public static AgentRunTurn RefusedTurn(SessionEnded ended)
    {
        var channel = Channel.CreateBounded<AgentStreamEvent>(1);
        channel.Writer.TryWrite(ended);
        channel.Writer.TryComplete();
        return new AgentRunTurn(AgentRunTurnOrigin.Sent, channel.Reader.ReadAllAsync(), Task.FromResult(ended));
    }

    /// <summary>What a run's end says of a process that outlived its own kill.</summary>
    public const string StillRunning = ", and its kill did not end it, so the process may still run";

    /// <summary>Wait for a killed run's process to go, a <paramref name="grace"/> at most: a host's own exit may wait on this, and a
    /// process nothing can end must not hold it. False when it is still there.</summary>
    public static async Task<bool> GoneAsync(Task pump, TimeSpan grace, TimeProvider time)
    {
        try
        {
            await pump.WaitAsync(grace, time).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    /// <summary>A turn the run's end finds open ends with the same cause, failed, whatever the run's own verdict: its work never
    /// finished.</summary>
    public static SessionEnded Cut(SessionEnded cause, CliAgentLoop.TurnWatch watch) =>
        CliAgentLoop.Stamp(cause.IsError
            ? cause
            : cause with
            {
                Verdict = ProviderVerdict.Failed, IsError = true, Subtype = AgentRunSubtypes.Over,
                Diagnostic = "the run was disposed while the turn was open.",
                Failure = new AgentFailure(AgentFailureKind.Fatal, "run-disposed"),
            }, watch);

    /// <summary>A run that never started: the refusal or fault that kept it from opening, as the run's own end.</summary>
    internal class OverRun(SessionEnded refusal) : IAgentRun
    {
        protected SessionEnded Refusal { get; } = refusal;

        public string? SessionId => null;

        public Task<SessionEnded> Ended { get; } = Task.FromResult(refusal);

        public IAsyncEnumerable<AgentRunTurn> WokenTurns { get; } = None();

        private static IAsyncEnumerable<AgentRunTurn> None()
        {
            var none = Channel.CreateBounded<AgentRunTurn>(1);
            none.Writer.TryComplete();
            return none.Reader.ReadAllAsync();
        }

        public Task<AgentRunTurn> SendAsync(AgentPrompt prompt, CancellationToken ct = default) =>
            Task.FromResult(Over(Refusal, sessionId: null));

        public Task<bool> StopAsync(CancellationToken ct = default) => Task.FromResult(false);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
