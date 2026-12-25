using Lyntai.Processes;

namespace Lyntai.Tests.Processes;

/// <summary>A PATH lookup in a host whose thread pool has no thread to spare. It takes every pool thread, so it runs alone.</summary>
[Collection(Collection)]
[CollectionDefinition(Collection, DisableParallelization = true)]
public class CommandLookupUnderLoadTests
{
    public const string Collection = "takes-the-thread-pool";

    [Fact]
    public void A_locator_that_answered_is_heard_while_every_pool_thread_is_taken()
    {
        // never disposed: an item still queued when the test ends waits on it afterwards
        var release = new ManualResetEventSlim();
        ThreadPool.GetMinThreads(out var workers, out _);
        // far past what the pool adds in the seconds the lookup is given
        var taken = Math.Max(ThreadPool.ThreadCount, workers) + 64;
        for (var i = 0; i < taken; i++) ThreadPool.UnsafeQueueUserWorkItem(_ => release.Wait(), null);

        string? located = null;
        // its own thread, or the lookup would wait for the pool itself
        var lookup = new Thread(() => located = ProcessRunner.Locate("node"));
        try
        {
            lookup.Start();
            Assert.True(lookup.Join(TimeSpan.FromSeconds(30)), "the lookup never came back");
        }
        finally
        {
            release.Set();
        }

        Assert.NotNull(located);
    }
}
