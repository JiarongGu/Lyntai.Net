using Lyntai.Agents;
using Lyntai.Inference;
using Lyntai.Processes;
using Lyntai.Tests.Fakes;
using Microsoft.Extensions.DependencyInjection;

namespace Lyntai.Tests.Agents;

/// <summary>The hand-over decision over every descriptor case: resume only when a session id was recorded, the
/// provider, door and account are the conversation's own, and the door states resume supported — otherwise a
/// new conversation handed the context. Pure; nothing is spawned.</summary>
public class AgentHandoverTests
{
    private static AgentProviderDescriptor Provider(string id, AgentSupport resume, string door = "cli") => new()
    {
        Id = id,
        Doors =
        [
            new AgentDoor
            {
                Id = door,
                Kind = "cli",
                Abilities = [.. AgentAbilities.All.Select(name => new AgentAbility(
                    name, name == AgentAbilities.Resume ? resume : AgentSupport.Unknown, AgentAbilitySource.Declared))],
            },
        ],
    };

    /// <summary>One turn: the host's words sent to an agent, and what the agent said.</summary>
    private static SessionContext Turn(SessionContext before, AgentConversationSource source, string? sessionId) => before
        .Append(new(SessionContextKind.Work, "build it") { Conversation = source }, SessionContextAuthor.Host)
        .Append(new(SessionContextKind.Standing, "built") { Conversation = source with { SessionId = sessionId } }, SessionContextAuthor.Agent);

    private static SessionContext Ran(string provider = "claude-cli", string door = "cli", string? account = null, string? sessionId = "s-1") =>
        Turn(SessionContext.Empty, new AgentConversationSource(provider, door, account), sessionId);

    [Fact]
    public void The_same_provider_door_and_account_with_resume_supported_resumes_with_the_recorded_token()
    {
        var decision = AgentHandover.Decide(Ran(), Provider("claude-cli", AgentSupport.Supported), "cli");

        Assert.Equal(new AgentHandoverDecision(AgentHandoverReason.Allowed, "s-1", 1), decision);
    }

    [Fact]
    public void The_same_named_account_resumes_and_a_different_one_does_not()
    {
        var target = Provider("claude-cli", AgentSupport.Supported);

        Assert.Equal(AgentHandoverReason.Allowed, AgentHandover.Decide(Ran(account: "work"), target, "cli", "work").Reason);
        Assert.Equal(AgentHandoverReason.AccountChanged, AgentHandover.Decide(Ran(account: "work"), target, "cli", "home").Reason);
        Assert.Equal(AgentHandoverReason.AccountChanged, AgentHandover.Decide(Ran(account: "work"), target, "cli").Reason);
        Assert.Equal(AgentHandoverReason.AccountChanged, AgentHandover.Decide(Ran(), target, "cli", "work").Reason);
        Assert.Equal(AgentHandoverReason.AccountChanged, AgentHandover.Decide(Ran(account: "Work"), target, "cli", "work").Reason);
    }

    [Theory]
    [InlineData(AgentSupport.Unsupported, AgentHandoverReason.ResumeUnsupported)]
    [InlineData(AgentSupport.Unknown, AgentHandoverReason.ResumeNotMeasured)]
    public void A_door_that_does_not_state_resume_supported_gets_a_fresh_session(AgentSupport support, AgentHandoverReason reason)
    {
        var decision = AgentHandover.Decide(Ran(), Provider("claude-cli", support), "cli");

        Assert.Equal(new AgentHandoverDecision(reason, null, 0), decision);
    }

    [Theory]
    [InlineData("codex-cli", "cli", AgentHandoverReason.ProviderChanged)]
    [InlineData("claude-cli", "acp", AgentHandoverReason.DoorChanged)]
    public void Another_provider_or_door_gets_a_fresh_session(string provider, string door, AgentHandoverReason reason)
    {
        var target = Provider(provider, AgentSupport.Supported, door);

        var decision = AgentHandover.Decide(Ran(), target, door);

        Assert.Equal(reason, decision.Reason);
        Assert.Null(decision.ResumeToken);
    }

    [Fact]
    public void A_door_the_provider_does_not_have_gets_a_fresh_session()
    {
        var decision = AgentHandover.Decide(Ran(), Provider("claude-cli", AgentSupport.Supported, door: "other"), "cli");

        Assert.Equal(AgentHandoverReason.NoSuchDoor, decision.Reason);
        Assert.Null(decision.ResumeToken);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void A_conversation_with_no_session_id_has_nothing_to_resume(string? sessionId)
    {
        var decision = AgentHandover.Decide(Ran(sessionId: sessionId), Provider("claude-cli", AgentSupport.Supported), "cli");

        Assert.Equal(AgentHandoverReason.NoConversation, decision.Reason);
        Assert.Null(decision.ResumeToken);
        Assert.Equal(AgentHandoverReason.NoConversation,
            AgentHandover.Decide(SessionContext.Empty, Provider("claude-cli", AgentSupport.Supported), "cli").Reason);
    }

    [Fact]
    public void The_conversation_is_the_latest_turn_that_gave_a_session_id()
    {
        var src = new AgentConversationSource("claude-cli", "cli");
        var context = Turn(Turn(Turn(SessionContext.Empty, src, "s-old"), src, "s-new"), src, null);

        var decision = AgentHandover.Decide(context, Provider("claude-cli", AgentSupport.Supported), "cli");

        Assert.Equal("s-new", decision.ResumeToken);
    }

    /// <summary>A resume carries the session's own thread, which never saw a newer turn another provider, door or account
    /// ran, so only a newest turn whose source is the session turn's own (and the target's) resumes; otherwise a fresh
    /// conversation is handed the context, for the reason the first differing field gives (the steward's ruling,
    /// <c>docs/DECISIONS.md</c> D338).</summary>
    [Theory]
    [InlineData("codex-cli", "cli", null, AgentHandoverReason.ProviderChanged)]
    [InlineData("claude-cli", "acp", null, AgentHandoverReason.DoorChanged)]
    [InlineData("claude-cli", "cli", "home", AgentHandoverReason.AccountChanged)]
    public void A_newer_turn_another_source_ran_without_a_session_id_is_not_resumed_over(
        string provider, string door, string? account, AgentHandoverReason reason)
    {
        var context = Turn(Ran(), new AgentConversationSource(provider, door, account), null);

        var decision = AgentHandover.Decide(context, Provider("claude-cli", AgentSupport.Supported), "cli");

        Assert.Equal(new AgentHandoverDecision(reason, null, 0), decision);
    }

    // ── over the registered providers: one source, the registry ─────────────────────────────────────

    public static TheoryData<string, string> Doors()
    {
        using var sp = Compose();
        var data = new TheoryData<string, string>();
        foreach (var provider in sp.GetRequiredService<AgentProviderRegistry>().All)
            foreach (var door in provider.Describe().Doors) data.Add(provider.Describe().Id, door.Id);
        return data;
    }

    private static ServiceProvider Compose()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IProcessRunner>(new FakeProcessRunner());
        services.AddLyntai(b => b.AddClaudeCliAgentSession(command: "claude").AddCodexCliAgentSession(command: "codex"));
        return services.BuildServiceProvider();
    }

    [Theory]
    [MemberData(nameof(Doors))]
    public void Each_registered_door_resumes_exactly_when_it_states_resume_supported(string providerId, string doorId)
    {
        using var sp = Compose();
        var descriptor = sp.GetRequiredService<AgentProviderRegistry>().Get(providerId).Describe();
        var decision = AgentHandover.Decide(Ran(providerId, doorId), descriptor, doorId);

        var supported = descriptor.Doors.Single(d => d.Id == doorId).SupportFor(AgentAbilities.Resume) == AgentSupport.Supported;
        Assert.Equal(supported ? "s-1" : null, decision.ResumeToken);
    }

    // ── how much the conversation was told ───────────────────────────────────────────────────────────

    [Fact]
    public void It_was_told_everything_up_to_the_last_request_that_left_a_trace_of_the_agents()
    {
        var target = Provider("claude-cli", AgentSupport.Supported);
        var src = new AgentConversationSource("claude-cli", "cli");
        var two = Turn(Ran(), src, "s-1");
        Assert.Equal(3, AgentHandover.Decide(two, target, "cli").Seen);

        // what the host wrote since, and a request that may never have reached it
        var more = two.Append(new(SessionContextKind.Decided, "not on Sunday"), SessionContextAuthor.Host)
            .Append(new(SessionContextKind.Work, "go on") { Conversation = src }, SessionContextAuthor.Host);
        Assert.Equal((3, "s-1"), (AgentHandover.Decide(more, target, "cli").Seen, AgentHandover.Decide(more, target, "cli").ResumeToken));
    }
}
