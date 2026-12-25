using System.Reflection;
using Lyntai.Benchmarks;
using Lyntai.Memory.Engines;
using Lyntai.Memory.Linking;
using Lyntai.Storage.InMemory;

namespace Lyntai.Tests.Memory.Corpus;

/// <summary>The one option a paired bench run turns on, and the configuration the two halves must share.</summary>
public class ReadOptionTests
{
    [Fact]
    public void Each_option_reaches_the_setting_it_names()
    {
        Assert.Null(ReadOption.Parse(["--locomo", "--retrieval"]));
        Assert.Equal(("hub-correction=10", 10), (ReadOption.Parse(["--with", "hub-correction=10"])!.Spec, ReadOption.Parse(["--with", "hub-correction=10"])!.HubCorrection));
        Assert.Equal(HubLimit.MutualNearest(8), ReadOption.Parse(["--with", "mutual-nearest=8"])!.HubLimit);
        Assert.Equal(HubLimit.MaxIncoming(12), ReadOption.Parse(["--with", "max-incoming=12"])!.HubLimit);
    }

    [Theory] // a typo would otherwise measure the default twice and report no difference
    [InlineData("--with")]
    [InlineData("--with", "hub-correction")]
    [InlineData("--with", "hub-correction=0")]
    [InlineData("--with", "kind-shares=1")]
    [InlineData("--with", "hub-correction=10", "--with", "max-incoming=10")]
    public void An_option_that_cannot_be_applied_is_refused(params string[] args) =>
        Assert.Throws<ArgumentException>(() => ReadOption.Parse(args));

    [Fact]
    public void An_applied_option_leaves_the_two_halves_one_configuration_and_an_unapplied_flag_does_not()
    {
        string[] off = ["--locomo", "--retrieval"], on = ["--locomo", "--with", "hub-correction=10", "--retrieval"];

        Assert.Equal(BenchResults.Configuration("b", off, null), BenchResults.Configuration("b", on, "hub-correction=10"));
        Assert.NotEqual(BenchResults.Configuration("b", off, null), BenchResults.Configuration("b", on, null));
        Assert.NotEqual(BenchResults.Configuration("b", off, null), BenchResults.Configuration("b", [.. off, "--full"], null));
    }

    [Fact] // the seam takes a whole set, so a policy the engine gains and this copy lacks would be a second difference
    public void The_linking_set_an_option_restates_is_the_engines_own_default()
    {
        var engine = new GraphMemoryEngine("e", new InMemoryMemoryGraphStore());
        var own = (IReadOnlyList<IMemoryLinkingPolicy>)typeof(GraphMemoryEngine)
            .GetField("_linking", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(engine)!;

        Assert.Equal(own.Select(p => p.GetType()), ReadOption.DefaultLinking(null).Select(p => p.GetType()));
    }
}
