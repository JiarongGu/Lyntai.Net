using System.Diagnostics;
using Lyntai.Processes;
using Lyntai.Tests.Fakes;

namespace Lyntai.Tests.Processes;

/// <summary>What a run ends besides its child, through real processes: the child starts a second process, which starts a
/// third and exits, so nothing links the third to the child but the job that holds them (<b>D424</b>).</summary>
public class ProcessTreeTests
{
    // argv[1] names the file the third process's pid lands in, written once the second has gone; argv[2] is 'stay' or
    // 'leave'. The third holds none of the pipes, and each process here ends by itself within 40s.
    private const string Child = """
        const { spawn } = require('child_process');
        const second = () => {
          const third = require('child_process').spawn(process.execPath, ['-e', 'setTimeout(() => {}, 40000)'], { detached: true, stdio: 'ignore' });
          console.log(third.pid);
          third.unref();
        };
        const stay = setTimeout(() => {}, 40000);
        const started = spawn(process.execPath, ['-e', '(' + second + ')()'], { stdio: ['ignore', 'pipe', 'ignore'] });
        let pid = '';
        started.stdout.on('data', d => pid += d);
        started.on('close', () => {
          const fs = require('fs');
          fs.writeFileSync(process.argv[1] + '.part', pid.trim());
          fs.renameSync(process.argv[1] + '.part', process.argv[1]);
          console.log('ready');
          if (process.argv[2] === 'leave') clearTimeout(stay);
        });
        """;

    private static async Task<int> ThirdAsync(string file)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!File.Exists(file))
        {
            Assert.True(DateTime.UtcNow < deadline, "the third process never started");
            await Task.Delay(50);
        }
        return int.Parse(await File.ReadAllTextAsync(file));
    }

    private static async Task AssertEndedAsync(int pid)
    {
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && ChildProcesses.Alive(pid)) await Task.Delay(50);
            Assert.False(ChildProcesses.Alive(pid), "a process whose own parent had exited was left running");
        }
        finally
        {
            ChildProcesses.End(pid);
        }
    }

    private static async Task DrainAsync(IAsyncEnumerable<string> lines)
    {
        await foreach (var _ in lines) { }
    }

    private const string OffWindows = "off Windows nothing reaches a process whose parent exited (D376)";

    [SkippableTheory]
    [InlineData("buffered")]
    [InlineData("streamed")]
    [InlineData("exchange")]
    public async Task A_cancelled_run_ends_a_process_whose_own_parent_had_already_exited(string door)
    {
        Skip.IfNot(OperatingSystem.IsWindows(), OffWindows);
        using var scratch = new ScratchDir("process-tree");
        var file = scratch.Combine("third.pid");
        string[] args = ["-e", Child, file, "stay"];
        var runner = new ProcessRunner();
        var outbox = System.Threading.Channels.Channel.CreateUnbounded<string>();   // never completed
        using var cts = new CancellationTokenSource();

        var run = door switch
        {
            "buffered" => runner.RunAsync("node", args, ct: cts.Token),
            "streamed" => DrainAsync(runner.StreamLinesAsync("node", args, ct: cts.Token)),
            _ => DrainAsync(runner.ExchangeLinesAsync("node", args, outbox.Reader.ReadAllAsync(), ct: cts.Token)),
        };
        var third = await ThirdAsync(file);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run).WaitAsync(TimeSpan.FromSeconds(30));
        await AssertEndedAsync(third);
    }

    [SkippableFact]
    public async Task A_run_past_its_ceiling_ends_a_process_whose_own_parent_had_already_exited()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), OffWindows);
        using var scratch = new ScratchDir("process-tree");
        var file = scratch.Combine("third.pid");
        var clock = new ManualTimeProvider();
        var runner = new ProcessRunner { CeilingClock = clock };

        var run = runner.RunAsync("node", ["-e", Child, file, "stay"], maxDuration: TimeSpan.FromSeconds(3));
        var third = await ThirdAsync(file);
        clock.Advance(TimeSpan.FromSeconds(3));

        Assert.Equal(ProcessTimeoutKind.MaxDuration, (await run.WaitAsync(TimeSpan.FromSeconds(30))).TimeoutKind);
        await AssertEndedAsync(third);
    }

    [SkippableFact]
    public async Task An_abandoned_stream_ends_a_process_whose_own_parent_had_already_exited()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), OffWindows);
        using var scratch = new ScratchDir("process-tree");
        var file = scratch.Combine("third.pid");

        await foreach (var line in new ProcessRunner().StreamLinesAsync("node", ["-e", Child, file, "stay"]))
            if (line == "ready") break;

        await AssertEndedAsync(await ThirdAsync(file));
    }

    // Every platform's promise: a command that starts something meant to outlive it is not undone by its own end.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_child_that_ends_by_itself_leaves_running_what_it_started_and_let_go_of(bool streamed)
    {
        using var scratch = new ScratchDir("process-tree");
        var file = scratch.Combine("third.pid");
        string[] args = ["-e", Child, file, "leave"];
        var runner = new ProcessRunner();

        await (streamed ? DrainAsync(runner.StreamLinesAsync("node", args)) : runner.RunAsync("node", args))
            .WaitAsync(TimeSpan.FromSeconds(30));

        var third = await ThirdAsync(file);
        try
        {
            await Task.Delay(500);   // an end, if one was asked for, lands well inside this
            Assert.True(ChildProcesses.Alive(third), "the run ended a process its child had left behind on purpose");
        }
        finally
        {
            ChildProcesses.End(third);
        }
    }

    // The handle closing is what the system does for a host process that dies during a run.
    [SkippableFact]
    public void Closing_the_handle_ends_what_the_run_had_not_let_go_of()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "a job object is Windows' own");
        using var child = Process.Start(new ProcessStartInfo("node", ["-e", "setTimeout(() => {}, 40000)"])
            { UseShellExecute = false, CreateNoWindow = true })!;
        try
        {
            var tree = ProcessTree.Hold(child);
            Assert.True(tree.IsHeld);

            tree.Dispose();

            Assert.True(child.WaitForExit(5000), "the child outlived the handle that held it");
            tree.Kill();   // a late kill, from a callback still on its way, finds nothing to do
        }
        finally
        {
            ChildProcesses.End(child.Id);
        }
    }
}
