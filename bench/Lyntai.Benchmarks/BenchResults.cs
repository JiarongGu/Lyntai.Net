using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Lyntai.Benchmarks;

/// <summary>The one per-question result shape every wired bench writes, so two runs can be compared PAIRED
/// by <c>node devtools/dev.mjs bench-compare</c> rather than by eye across two console tables.
///
/// <para>One JSONL row per arm × question into <c>devtools/_bench-results/&lt;bench&gt;-&lt;stamp&gt;.jsonl</c>:
/// <c>bench</c>, <c>metric</c>, <c>arm</c>, <c>question</c>, <c>hit</c> (<c>null</c> = not decidable for this
/// arm, which a pairing must skip rather than score as a miss), optional <c>score</c> / <c>latencyMs</c>,
/// <c>configuration</c>, <c>run</c> and <c>commit</c> (<see cref="BenchCommit"/>, absent when unknown). The schema is read by
/// <c>devtools/scripts/bench-compare.mjs</c>; change both or neither.</para>
///
/// <para><c>configuration</c> hashes the run's arguments and every <c>LYNTAI_*</c> variable (the model
/// names and endpoints live there), so two runs that differ in either refuse to pair unless told.</para>
///
/// <para><c>option</c> is the one default-off option the run turned on (<c>--with</c>), written only by a bench that
/// APPLIED it. It stays out of the hash, so a run with it and a run without it pair on everything else, and
/// <c>bench-compare</c> names it as the difference. <c>shard</c> is the part of a split run a file holds (<see cref="BenchShard"/>),
/// outside the hash for the same reason: the parts of one run are one configuration.</para>
/// </summary>
internal sealed class BenchResults(string bench, string metric, IEnumerable<string> args, string? option = null,
    BenchShard? shard = null)
{
    /// <summary>The flag that turns one default-off option on for a run.</summary>
    internal const string OptionFlag = "--with";

    private readonly List<string> _rows = [];
    private readonly string _run = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
    private readonly string _configuration = Configuration(bench, args, option, shard);
    private readonly string? _commit = GitCommit();

    /// <summary>One arm's outcome on one question. <paramref name="question"/> must be stable across runs
    /// and samples — a dataset id, never a position in this run's sample. <paramref name="page"/> is what the arm returned, in
    /// order, kept as a hash: an option that changed no page was not measured, whatever its hit rates say.</summary>
    internal void Add(string arm, string question, bool? hit, double? score = null, double? latencyMs = null,
        IEnumerable<string>? page = null)
    {
        var row = new Dictionary<string, object?>
        {
            ["bench"] = bench, ["metric"] = metric, ["arm"] = arm, ["question"] = question, ["hit"] = hit,
        };
        if (score is { } s) row["score"] = Math.Round(s, 4);
        if (latencyMs is { } l) row["latencyMs"] = Math.Round(l, 1);
        if (page is not null) row["page"] = Fingerprint(page);
        row["configuration"] = _configuration;
        if (option is not null) row["option"] = option;
        if (shard is not null) row["shard"] = shard.Spec;
        row["run"] = _run;
        if (_commit is not null) row["commit"] = _commit;
        _rows.Add(JsonSerializer.Serialize(row));
    }

    /// <summary>Writes the file and says where; writes nothing, and says so, when no row was added.</summary>
    internal async Task WriteAsync(string suffix = "")
    {
        if (_rows.Count == 0)
        {
            Console.WriteLine($"\n  results: no per-question rows in this mode, so no {bench} results file.");
            return;
        }

        var dir = Path.Combine("devtools", "_bench-results");
        Directory.CreateDirectory(dir);
        var part = shard is null ? "" : $"-part{shard.Index}of{shard.Of}";
        var file = await WriteNewAsync(Path.Combine(dir, $"{bench}-{DateTime.Now:yyyyMMdd-HHmmss}{part}{suffix}"), _rows);
        Console.WriteLine($"\n  results: {_rows.Count} row(s), configuration {_configuration} → {file}");
    }

    /// <summary>Writes a file no run wrote before and returns its name. Runs side by side can end in the same second, and the
    /// stamp alone would let the later one replace the earlier.</summary>
    internal static async Task<string> WriteNewAsync(string stem, IEnumerable<string> lines, string extension = ".jsonl")
    {
        FileStream? stream = null;
        for (var again = 1; stream is null; again++)
        {
            var file = again == 1 ? $"{stem}{extension}" : $"{stem}-{again}{extension}";
            try { stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write); }
            catch (IOException) when (File.Exists(file)) { }
        }

        await using var writer = new StreamWriter(stream);
        foreach (var line in lines) await writer.WriteLineAsync(line);
        return Path.GetRelativePath(".", stream.Name);
    }

    /// <summary>The hash two runs must share to pair. An applied <paramref name="option"/> or <paramref name="shard"/> leaves
    /// its flag out; a flag no bench applied stays in, so it can never pass for the difference.</summary>
    internal static string Configuration(string bench, IEnumerable<string> args, string? option, BenchShard? shard = null)
    {
        var kept = args.ToList();
        foreach (var applied in new[] { option is null ? null : OptionFlag, shard is null ? null : BenchShard.Flag })
            if (applied is not null && kept.IndexOf(applied) is >= 0 and var at) kept.RemoveRange(at, Math.Min(2, kept.Count - at));
        var environment = Environment.GetEnvironmentVariables().Keys.OfType<string>()
            .Where(k => k.StartsWith("LYNTAI_", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal)
            .Select(k => $"{k}={Environment.GetEnvironmentVariable(k)}");
        return Fingerprint([bench, .. kept, .. environment], '\n');
    }

    /// <summary>A short hash of some texts, for an id that must change when they do.</summary>
    internal static string Fingerprint(IEnumerable<string> texts, char separator = '\u001e') =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(separator, texts))))[..12];

    /// <summary>The version of the code this process measured (<see cref="BenchCommit"/>); null when git named none.</summary>
    internal static string? GitCommit() => BenchCommit.Measured;
}
