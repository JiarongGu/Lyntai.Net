using Lyntai.Benchmarks;

namespace Lyntai.Tests.Memory.Corpus;

/// <summary>A bench run split into parts, and what its results files are called.</summary>
public class BenchShardTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    public void The_parts_hold_every_unit_once(int of)
    {
        var parts = Enumerable.Range(1, of).Select(i => BenchShard.Parse(["--shard", $"{i}/{of}"])!).ToList();

        Assert.All(Enumerable.Range(0, 10), unit => Assert.Single(parts, p => p.Holds(unit)));
    }

    [Theory] // a part that is not one would run the whole sample, or none of it, under a part's name
    [InlineData("--shard")]
    [InlineData("--shard", "2")]
    [InlineData("--shard", "0/3")]
    [InlineData("--shard", "4/3")]
    [InlineData("--shard", "1/2/3")]
    [InlineData("--shard", "1/2", "--shard", "2/2")]
    public void What_names_no_part_is_refused(params string[] args) =>
        Assert.Throws<ArgumentException>(() => BenchShard.Parse(args));

    [Fact]
    public void The_parts_of_a_run_and_the_whole_run_are_one_configuration()
    {
        string[] whole = ["--sweep", "--seeds", "30"];
        string Part(string spec, string? option = null) => BenchResults.Configuration("b",
            [.. whole, .. option is null ? Array.Empty<string>() : ["--with", option], "--shard", spec], option, BenchShard.Parse(["--shard", spec]));

        Assert.Equal(BenchResults.Configuration("b", whole, null), Part("1/3"));
        Assert.Equal(Part("1/3"), Part("2/3", "hub-correction=10"));
        Assert.NotEqual(Part("1/3"), BenchResults.Configuration("b", [.. whole, "--shard", "1/3"], null)); // a bench that ignored the flag
    }

    [Fact] // two runs side by side can end in the same second
    public async Task A_results_file_never_replaces_another_runs()
    {
        var folder = Directory.CreateTempSubdirectory("lyntai-bench-").FullName;
        try
        {
            var stem = Path.Combine(folder, "bench-20260101-000000");
            var files = new[] { await BenchResults.WriteNewAsync(stem, ["first"]), await BenchResults.WriteNewAsync(stem, ["second"]) };

            Assert.Equal(["first", "second"], files.Select(f => File.ReadAllText(f).Trim()));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
