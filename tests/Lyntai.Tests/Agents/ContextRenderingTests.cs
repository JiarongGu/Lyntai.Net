using Lyntai.Agents;

namespace Lyntai.Tests.Agents;

/// <summary>The rendering port: what a provider states per form, the Resume form (the conversation's own, plus the host's
/// entries since) and the Prompt form (a bounded head plus files) under <see cref="AgentHandover"/>'s judgement, and the Seed form
/// refused where no writer stands behind it (the written one is <c>ConversationSeedTests</c>). Pure; nothing is spawned.</summary>
public class ContextRenderingTests
{
    private static AgentProviderDescriptor Provider(string id = "claude-cli", AgentSupport resume = AgentSupport.Supported) => new()
    {
        Id = id,
        Doors =
        [
            new AgentDoor
            {
                Id = "cli", Kind = "cli",
                Abilities = [.. AgentAbilities.All.Select(name => new AgentAbility(
                    name, name == AgentAbilities.Resume ? resume : AgentSupport.Unknown, AgentAbilitySource.Declared))],
            },
        ],
    };

    private static StandardContextRendering Rendering(AgentSupport resume = AgentSupport.Supported, int budget = 6000) =>
        new(Provider(resume: resume), new SessionContextOptions { PromptBudget = budget });

    private static SessionContext Add(SessionContext c, SessionContextKind kind, string text, string id,
        SessionContextAuthor author = SessionContextAuthor.Host, string? supersedes = null) =>
        c.Append(new SessionContextNote(kind, text) { Id = id, Supersedes = supersedes }, author);

    private static SessionContext Told()
    {
        var c = Add(SessionContext.Empty, SessionContextKind.Work, "Fix the login test.", "w1");
        c = Add(c, SessionContextKind.Decided, "Use a retry.", "d1");
        return c;
    }

    /// <summary>The same, told to an agent whose conversation answered.</summary>
    private static SessionContext Ran(SessionContext? before = null, string provider = "claude-cli", string? sessionId = "s-1") => (before ?? Told())
        .Append(new(SessionContextKind.Work, "go") { Conversation = new(provider, "cli") }, SessionContextAuthor.Host)
        .Append(new(SessionContextKind.Standing, "I fixed the race.") { Conversation = new(provider, "cli") { SessionId = sessionId } }, SessionContextAuthor.Agent);

    private static ContextRenderRequest Resume => new(ContextForm.Resume, "cli");

    // ── abilities ────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(AgentSupport.Supported)]
    [InlineData(AgentSupport.Unsupported)]
    [InlineData(AgentSupport.Unknown)]
    public void Resume_is_what_the_door_states_and_prompt_is_every_doors_floor(AgentSupport resume)
    {
        var r = Rendering(resume);

        Assert.Equal(resume, r.SupportFor(ContextForm.Resume, "cli"));
        Assert.Equal(AgentSupport.Supported, r.SupportFor(ContextForm.Prompt, "cli"));
        Assert.Equal(AgentSupport.Unknown, r.SupportFor(ContextForm.Seed, "cli"));
        Assert.Equal(AgentSupport.Unsupported, r.SupportFor(ContextForm.Prompt, "acp"));
    }

    [Fact]
    public void A_budget_under_one_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Rendering(budget: 0));
    }

    // ── Prompt ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Prompt_is_the_head_under_the_providers_budget_with_the_files_it_points_to()
    {
        var c = Told();
        for (var i = 1; i <= 6; i++) c = Add(c, SessionContextKind.Found, $"finding {i} " + new string('x', 80), $"f{i}");
        var full = Rendering().Render(c, new ContextRenderRequest(ContextForm.Prompt, "cli")).Rendered!;
        var small = Rendering(budget: full.Characters - 200).Render(c, new ContextRenderRequest(ContextForm.Prompt, "cli")).Rendered!;

        Assert.True(full.Omitted.IsNone);
        Assert.True(small.WithinBound);
        Assert.True(small.Characters <= full.Characters - 200);
        Assert.True(small.Omitted.Found > 0);
        Assert.Equal(ContextForm.Prompt, small.Form);
        Assert.Null(small.ResumeToken);
        // every finding is in the file though the head dropped some
        var found = small.Files.Single(f => f.Name == "found.md").Text;
        for (var i = 1; i <= 6; i++) Assert.Contains($"[f{i}] finding {i} ", found);
    }

    [Fact]
    public void Prompt_clears_the_token_and_leads_the_prompt_with_the_head_then_the_request_after_the_marker()
    {
        var rendered = Rendering().Render(Told(), new ContextRenderRequest(ContextForm.Prompt, "cli")).Rendered!;

        var next = rendered.Apply(new AgentSessionOptions { Prompt = "now ship it", ResumeToken = "stale" });

        Assert.Null(next.ResumeToken);
        Assert.Equal(rendered.Text + "\nNEW REQUEST FROM THE HOST\nnow ship it", next.Prompt);
    }

    [Fact]
    public void Prompt_on_a_door_the_provider_does_not_have_is_refused()
    {
        var result = Rendering().Render(Told(), new ContextRenderRequest(ContextForm.Prompt, "acp"));

        Assert.Null(result.Rendered);
        Assert.Equal(new ContextRefusal(ContextForm.Prompt, ContextRefusalKind.FormUnsupported), result.Refusal);
    }

    // ── Resume ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Resume_hands_the_conversations_token_and_only_the_hosts_entries_since_it_was_told()
    {
        var c = Ran();
        c = Add(c, SessionContextKind.Decided, "Fix the race instead.", "d2", supersedes: "d1");
        c = Add(c, SessionContextKind.Found, "CI runs on one core.", "f1");

        var result = Rendering().Render(c, Resume);

        var r = result.Rendered!;
        Assert.Equal(ContextForm.Resume, r.Form);
        Assert.Equal("s-1", r.ResumeToken);
        Assert.Equal(
            "SESSION CONTEXT UPDATE\n" +
            "Since you were last told, the host recorded the following, in order. What an entry replaces no longer holds.\n" +
            "\n[d2] (in place of d1) decided, replaces \"Use a retry.\": Fix the race instead.\n" +
            "\n[f1] found: CI runs on one core.\n",
            r.Text);
        Assert.DoesNotContain("I fixed the race", r.Text);   // its own words are not said back to it
        Assert.DoesNotContain("Fix the login test", r.Text); // what it already heard is not said again
        Assert.Contains(r.Files, f => f.Name == "history.md");  // kept up to date where the host places them
    }

    [Fact]
    public void Resume_apply_sets_the_token_and_leads_the_prompt_with_the_words()
    {
        var c = Add(Ran(), SessionContextKind.Found, "CI runs on one core.", "f1");
        var r = Rendering().Render(c, Resume).Rendered!;

        var next = r.Apply(new AgentSessionOptions { Prompt = "continue" });

        Assert.Equal("s-1", next.ResumeToken);
        Assert.Equal(r.Text + "\nNEW REQUEST FROM THE HOST\ncontinue", next.Prompt);
    }

    [Fact]
    public void Resume_with_nothing_new_hands_no_words_and_leaves_the_prompt_alone()
    {
        var r = Rendering().Render(Ran(), Resume).Rendered!;

        Assert.Equal("", r.Text);
        Assert.Equal(0, r.Characters);
        Assert.Equal("continue", r.Apply(new AgentSessionOptions { Prompt = "continue" }).Prompt);
        Assert.Equal("s-1", r.Apply(new AgentSessionOptions { Prompt = "continue" }).ResumeToken);
    }

    [Fact]
    public void A_re_wake_after_a_check_hands_only_the_verdict()
    {
        var c = Ran(Add(Told(), SessionContextKind.Tree, "3 files changed.", "t1"));
        c = Add(c, SessionContextKind.Standing, "The check passed: 120 of 120.", "s1");

        var r = Rendering().Render(c, Resume).Rendered!;

        Assert.Contains("The check passed: 120 of 120.", r.Text);
        Assert.DoesNotContain("3 files changed", r.Text);
        Assert.DoesNotContain("Use a retry", r.Text);
    }

    [Theory]
    [InlineData("codex-cli", AgentHandoverReason.ProviderChanged)]
    public void Resume_over_another_providers_conversation_is_refused_with_the_handover_reason(string ranOn, AgentHandoverReason reason)
    {
        var result = Rendering().Render(Ran(provider: ranOn), Resume);

        Assert.Null(result.Rendered);
        Assert.Equal(new ContextRefusal(ContextForm.Resume, ContextRefusalKind.ConversationNotResumable) { Handover = reason }, result.Refusal);
    }

    [Theory]
    [InlineData(AgentSupport.Unsupported, AgentHandoverReason.ResumeUnsupported)]
    [InlineData(AgentSupport.Unknown, AgentHandoverReason.ResumeNotMeasured)]
    public void Resume_on_a_door_that_does_not_state_it_is_refused(AgentSupport support, AgentHandoverReason reason)
    {
        var result = Rendering(support).Render(Ran(), Resume);

        Assert.Equal(reason, result.Refusal!.Handover);
    }

    [Fact]
    public void Resume_with_no_conversation_recorded_is_refused()
    {
        var result = Rendering().Render(Told(), Resume);

        Assert.Equal(AgentHandoverReason.NoConversation, result.Refusal!.Handover);
    }

    [Fact]
    public void An_empty_context_has_no_first_words_and_a_blank_door_is_a_mistake()
    {
        Assert.Equal("", Rendering().Render(SessionContext.Empty, new ContextRenderRequest(ContextForm.Prompt, "cli")).Rendered!.Text);
        Assert.Throws<ArgumentException>(() => Rendering().Render(Told(), new ContextRenderRequest(ContextForm.Prompt, " ")));
    }

    // ── Seed ─────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Seed_with_no_writer_behind_it_is_refused_as_not_measured()
    {
        var result = Rendering().Render(Told(), new ContextRenderRequest(ContextForm.Seed, "cli"));

        Assert.Null(result.Rendered);
        Assert.Equal(new ContextRefusal(ContextForm.Seed, ContextRefusalKind.FormNotMeasured), result.Refusal);
    }
}
