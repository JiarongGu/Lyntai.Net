using Lyntai.Processes;

namespace Lyntai.Benchmarks;

/// <summary>Which code a bench measured, as its results name it: the commit, then <see cref="Dirty"/> when the code a bench
/// runs had uncommitted changes, or <see cref="Unknown"/> when git did not say whether it had. Null when git named no commit.
///
/// <para>It is a note beside a measurement, so git may neither hold the measurement up nor have its answer guessed: each
/// question has a limit, and one left unanswered is said on stderr and recorded as unknown, never as clean.</para></summary>
internal static class BenchCommit
{
    /// <summary>The commit alone would name code that did not run.</summary>
    internal const string Dirty = "+dirty";

    /// <summary>Whether the commit names what ran was not learned.</summary>
    internal const string Unknown = "+unknown";

    private static readonly Lazy<string?> First = new(() => Read(new ProcessRunner(), TimeSpan.FromSeconds(30), Console.Error));

    /// <summary>The answer of this process's first question, kept: a run's files and its report then name one version, though the
    /// tree moves under a long run, and a git that does not answer is waited for once.</summary>
    internal static string? Measured => First.Value;

    /// <summary>Asks git, giving each of the two questions at most <paramref name="limit"/>.</summary>
    internal static string? Read(IProcessRunner runner, TimeSpan limit, TextWriter log)
    {
        if (Ask(runner, limit, log, "rev-parse", "--short", "HEAD") is not { Length: > 0 } sha) return null;
        // without the lock: a status ended at its limit would leave .git/index.lock behind and block the next commit
        return Ask(runner, limit, log, "--no-optional-locks", "status", "--porcelain", "--", ":/src", ":/bench", ":/tests") switch
        {
            null => sha + Unknown,
            "" => sha,
            _ => sha + Dirty,
        };
    }

    /// <summary>What git answered, or null, with the reason logged, when it did not.</summary>
    private static string? Ask(IProcessRunner runner, TimeSpan limit, TextWriter log, params string[] args)
    {
        string reason;
        try
        {
            // the second limit is for a child the runner's kill cannot end, which the runner itself would wait on
            var result = Task.Run(() => runner.RunAsync("git", args, maxDuration: limit)).WaitAsync(limit * 1.5).GetAwaiter().GetResult();
            var said = result.StdOut.Trim();
            if (result.TimedOut) reason = NoAnswer(limit);
            else if (result.ExitCode != 0) reason = $"exited {result.ExitCode}: {result.StdErrTail(200)}";
            // a status that could not read a folder still exits 0, and lists nothing in it
            else if (said.Length == 0 && result.StdErrTail(200) is { Length: > 0 } complaint) reason = $"listed nothing and warned: {complaint}";
            else return said;
        }
        catch (TimeoutException) { reason = NoAnswer(limit); }
        catch (Exception ex) { reason = $"did not run: {ex.Message}"; }

        log.WriteLine($"  commit: `git {string.Join(' ', args)}` {reason}. The results say unknown for it.");
        return null;
    }

    private static string NoAnswer(TimeSpan limit) => $"gave no answer in {limit.TotalSeconds:0.#}s";
}
