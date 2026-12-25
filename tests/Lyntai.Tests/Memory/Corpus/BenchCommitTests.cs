using Lyntai.Benchmarks;
using Lyntai.Processes;

namespace Lyntai.Tests.Memory.Corpus;

/// <summary>The version a bench writes beside its results: never a guess, and never what a measurement waits on.</summary>
public class BenchCommitTests
{
    private static readonly TimeSpan Ample = TimeSpan.FromSeconds(30);
    private static readonly ProcessResult Head = new(0, "abc1234\n", "");

    [Fact]
    public void A_tree_git_calls_clean_is_the_commit_alone_and_a_changed_one_is_dirty()
    {
        Assert.Equal(("abc1234", ""), Read(Head, new(0, "", "")));
        Assert.Equal(("abc1234+dirty", ""), Read(Head, new(0, " M src/a.cs\n", "warning: something else")));
    }

    [Fact]
    public void A_tree_git_did_not_answer_for_is_unknown_and_says_why()
    {
        AssertUnknown("abc1234+unknown", "exited 128: fatal: index file corrupt", Read(Head, new(128, "", "fatal: index file corrupt")));
        AssertUnknown("abc1234+unknown", "gave no answer in 30s", Read(Head, new(-1, "", "", ProcessTimeoutKind.MaxDuration)));
        // exit 0 with nothing listed, because the folder could not be read
        AssertUnknown("abc1234+unknown", "warned: warning: could not open directory", Read(Head, new(0, "", "warning: could not open directory 'src/x/'")));
    }

    [Fact]
    public void Without_a_commit_nothing_is_recorded_and_the_tree_is_not_asked_about()
    {
        // one answer scripted, so a second question would be reported as one that did not run
        AssertUnknown(null, "exited 128: fatal: not a git repository", Read(new ProcessResult(128, "", "fatal: not a git repository")));
        AssertUnknown(null, "did not run: no git here", Read(new Scripted(() => throw new System.ComponentModel.Win32Exception("no git here")), Ample));
    }

    [Fact] // a status holds the index lock while it refreshes, and one ended there would leave the lock behind
    public void The_tree_is_asked_about_without_taking_the_index_lock()
    {
        var git = new Scripted(() => Head, () => new(0, "", ""));

        Read(git, Ample);

        Assert.Equal(["--no-optional-locks", "status"], git.Asked[1].Take(2));
    }

    [Fact]
    public void A_git_that_never_ends_is_given_up_on()
    {
        var read = Read(new Child("setTimeout(() => {}, 60000)"), TimeSpan.FromSeconds(1));

        AssertUnknown(null, "gave no answer in 1s", read);
    }

    [Fact] // one the kill cannot end: the runner waits for it, and the bench must not
    public void A_run_that_never_comes_back_is_given_up_on()
    {
        var read = Read(new Scripted(() => Head, () => null), TimeSpan.FromSeconds(1));

        AssertUnknown("abc1234+unknown", "gave no answer in 1s", read);
    }

    [Fact] // a full stderr pipe stops the child until somebody reads it
    public void A_git_that_fills_its_error_stream_first_is_still_heard()
    {
        var git = new Child("require('fs').writeSync(2, 'e'.repeat(1 << 20)); console.log('abc1234')");

        Assert.Equal("abc1234+dirty", Read(git, Ample).Commit);
    }

    private static void AssertUnknown(string? commit, string reason, (string? Commit, string Log) read)
    {
        Assert.Equal(commit, read.Commit);
        Assert.Contains(reason, read.Log);
        Assert.Single(read.Log.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    private static (string? Commit, string Log) Read(params ProcessResult[] answers) =>
        Read(new Scripted([.. answers.Select(a => (Func<ProcessResult?>)(() => a))]), Ample);

    private static (string? Commit, string Log) Read(IProcessRunner git, TimeSpan limit)
    {
        var log = new StringWriter();
        return (BenchCommit.Read(git, limit, log), log.ToString());
    }

    /// <summary>Answers each question in turn; a null answer never comes.</summary>
    private sealed class Scripted(params Func<ProcessResult?>[] answers) : Git
    {
        protected override Task<ProcessResult> AnswerAsync(IReadOnlyList<string> args, TimeSpan? limit) =>
            answers[Asked.Count - 1]() is { } answer ? Task.FromResult(answer) : new TaskCompletionSource<ProcessResult>().Task;
    }

    /// <summary>A real child in git's place, through the runner the benches use.</summary>
    private sealed class Child(string script) : Git
    {
        protected override Task<ProcessResult> AnswerAsync(IReadOnlyList<string> args, TimeSpan? limit) =>
            new ProcessRunner().RunAsync("node", ["-e", script, "--", .. args], maxDuration: limit);
    }

    private abstract class Git : IProcessRunner
    {
        public List<IReadOnlyList<string>> Asked { get; } = [];

        protected abstract Task<ProcessResult> AnswerAsync(IReadOnlyList<string> args, TimeSpan? limit);

        public Task<ProcessResult> RunAsync(string command, IReadOnlyList<string> args, string? stdin = null,
            TimeSpan? inactivityTimeout = null, TimeSpan? maxDuration = null, string? workingDirectory = null,
            IReadOnlyDictionary<string, string?>? environment = null, CancellationToken ct = default)
        {
            Assert.Equal("git", command);
            Asked.Add(args);
            return AnswerAsync(args, maxDuration);
        }

        public IAsyncEnumerable<string> StreamLinesAsync(string command, IReadOnlyList<string> args, string? stdin = null,
            TimeSpan? inactivityTimeout = null, TimeSpan? maxDuration = null, string? workingDirectory = null,
            IReadOnlyDictionary<string, string?>? environment = null, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
