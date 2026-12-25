using Lyntai.Inference;
using Lyntai.Tests.Fakes;
using Microsoft.Extensions.DependencyInjection;

namespace Lyntai.Tests.Inference;

/// <summary>What the default client routes over when the host stated no list: the only backend that serves text, and nothing
/// when there are several to order. A stated list is never second-guessed.</summary>
public class SoleTextBackendTests
{
    private readonly FakeTextProvider _chat = new("chat");
    private static readonly TextRequest Ask = new() { Messages = [TextMessage.User("hi")] };

    private ServiceProvider Build(Action<LyntaiBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddLyntai(b => configure(b.AddProvider(_ => _chat)));
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task The_only_text_backend_answers_beside_an_embedder_on_both_doors()
    {
        using var sp = Build(b => b.AddProvider(_ => new FakeVectorProvider(8)).AddTextClient("judge", _ => { }));

        Assert.Equal(ProviderVerdict.Ok, (await sp.GetRequiredService<ITextClient>().CompleteAsync(Ask)).Verdict);
        Assert.Equal(ProviderVerdict.Ok, (await sp.GetRequiredService<ITextClientFactory>().Get("judge").CompleteAsync(Ask)).Verdict);
        Assert.NotNull(await sp.GetRequiredService<ITextClient>().GetCapabilitiesAsync(Ask));
        await foreach (var _ in sp.GetRequiredService<ITextClient>().StreamAsync(Ask)) { }
        Assert.Equal(3, _chat.Calls.Count);
    }

    [Fact]
    public async Task Two_text_backends_need_an_order_so_neither_is_called_and_the_reply_says_where_to_state_one()
    {
        var other = new FakeTextProvider("other");
        using var sp = Build(b => b.AddProvider(_ => other));

        var reply = await sp.GetRequiredService<ITextClient>().CompleteAsync(Ask);

        Assert.Equal(ProviderVerdict.Failed, reply.Verdict);
        Assert.Contains("UseDefaultCandidates", reply.Detail);
        Assert.Empty(_chat.Calls);
        Assert.Empty(other.Calls);
    }

    [Fact]
    public async Task A_stated_list_that_names_another_backend_is_not_overruled()
    {
        using var sp = Build(b => b.UseDefaultCandidates("absent"));

        var reply = await sp.GetRequiredService<ITextClient>().CompleteAsync(Ask);

        Assert.Equal(ProviderVerdict.Failed, reply.Verdict);
        Assert.Contains("absent", reply.Detail);
        Assert.Empty(_chat.Calls);
    }

    [Fact]
    public async Task A_run_time_registry_states_its_own_list_since_what_is_the_only_backend_changes()
    {
        using var sp = Build(b => b.UseTextProviderRegistry());

        Assert.Equal(ProviderVerdict.Failed, (await sp.GetRequiredService<ITextClient>().CompleteAsync(Ask)).Verdict);
        Assert.Empty(_chat.Calls);
    }

    [Fact]
    public async Task A_list_stated_after_composition_still_takes()
    {
        using var sp = Build(_ => { });
        var client = sp.GetRequiredService<ITextClient>();

        sp.GetRequiredService<LyntaiOptions>().DefaultCandidates.Add(new ProviderCandidate("chat", "pinned"));
        await client.CompleteAsync(Ask);

        Assert.Equal("pinned", Assert.Single(_chat.Calls).Model);
    }
}
