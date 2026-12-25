using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using Lyntai.Inference;
using Lyntai.Inference.Budgeting;
using Lyntai.Inference.Cli;
using Lyntai.Processes;
using Lyntai.Providers.Http;
using Lyntai.Tests.Fakes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Lyntai.Tests.Inference;

/// <summary>What a call that ends with NO answer still owes the ledger: a cancel, a stream left early or a fault does
/// not unspend what a backend already reported, and it is settled once, with a hold and without one. A figure nobody
/// reported is never made up. The generic router's own cases are <see cref="UsageReservationBudgetTests"/>'.</summary>
public class UnansweredCallSpendTests
{
    private static readonly TextUsage Seven = new(7, 0, CostUsd: 0.125);

    private static TextRequest Ask() => new() { Messages = [TextMessage.User("q")] };

    private static LyntaiOptions Options(double? hold)
    {
        var options = new LyntaiOptions { DefaultCandidates = { new("first"), new("second") } };
        options.Budget.MaxCostUsd = 1.0;
        options.Budget.ReserveCostUsd = hold;
        return options;
    }

    private static async Task<bool> NothingHeld(IReservingUsageTracker tracker) =>
        (await tracker.ReserveAsync(new("probe", new ProviderUsage(CostUsd: 1.0 - (await tracker.TotalAsync()).CostUsd),
            new UsageCaps(MaxCostUsd: 1.0), DateTimeOffset.UtcNow.AddMinutes(1)))).Granted;

    /// <summary>A text backend whose attempt is a function, answering both doors with it unless its stream is given.</summary>
    private sealed class ActingProvider(string id, Func<CancellationToken, Task<TextResponse>> act) : IModelProvider
    {
        public Func<CancellationToken, IAsyncEnumerable<TextChunk>>? Stream { get; init; }
        public int Asked { get; private set; }
        public string Id => id;
        public bool IsAvailable => true;
        public ProviderCapabilities Capabilities { get; } = new()
        {
            Accepts = [ProviderKinds.Text],
            Produces = [ProviderKinds.Text],
            Operations = [ProviderOperation.Complete, ProviderOperation.Stream],
        };

        public Task<TextResponse> CompleteAsync(TextRequest req, CancellationToken ct = default)
        {
            Asked++;
            return act(ct);
        }

        public async IAsyncEnumerable<TextChunk> StreamAsync(TextRequest req, [EnumeratorCancellation] CancellationToken ct = default)
        {
            Asked++;
            if (Stream is not null)
            {
                await foreach (var chunk in Stream(ct).WithCancellation(ct)) yield return chunk;
                yield break;
            }
            var reply = await act(ct);
            if (reply.Verdict != ProviderVerdict.Ok)
            {
                yield return TextChunk.Error(reply.Verdict, reply.Detail) with { Usage = reply.Usage };
                yield break;
            }
            yield return TextChunk.Content(reply.Text);
            yield return TextChunk.Final(reply.Usage);
        }
    }

    private static ActingProvider Failing(TextUsage? usage, Func<Task>? after = null, string id = "first") => new(id, async _ =>
    {
        if (after is not null) await after();
        return new TextResponse("", ProviderVerdict.Failed, usage, "malformed");
    });

    private static ActingProvider Streaming(Func<CancellationToken, IAsyncEnumerable<TextChunk>> stream, string id = "second") =>
        new(id, _ => throw new NotSupportedException()) { Stream = stream };

    private static BudgetedTextClient Client(
        IUsageTracker tracker, LyntaiOptions options, IEnumerable<IModelProvider> providers, ILogger<BudgetedTextClient>? logger = null) =>
        new(new TextClient(new TextRouter(providers, new DeadHostTracker(), options), options), tracker, options, logger);

    private static async Task Read(ITextClient client, bool stream, CancellationToken ct)
    {
        if (!stream)
        {
            await client.CompleteAsync(Ask(), ct);
            return;
        }
        await foreach (var _ in client.StreamAsync(Ask(), ct)) { }
    }

    // ---- between two attempts --------------------------------------------------------------------------

    public enum Ending { Answered, CancelledInFlight, CancelledBeforeTheNextAttempt, CancelledInTheBackoff }

    private static async Task<InMemoryUsageTracker> LedgerAfter(Ending ending, bool stream, double? hold, TextUsage? usage)
    {
        var tracker = new InMemoryUsageTracker();
        var options = Options(hold);
        using var cts = new CancellationTokenSource();
        if (ending == Ending.CancelledInTheBackoff)
        {
            options.Routing.Retry(ProviderVerdict.Failed, 1);
            options.Routing.RetryBackoff = TimeSpan.FromMinutes(5);
        }
        var first = Failing(usage, async () =>
        {
            if (ending == Ending.CancelledBeforeTheNextAttempt) await cts.CancelAsync();
            if (ending == Ending.CancelledInTheBackoff) cts.CancelAfter(TimeSpan.FromMilliseconds(50));
        });
        var second = new ActingProvider("second", async ct =>
        {
            if (ending == Ending.CancelledInFlight) await cts.CancelAsync();
            ct.ThrowIfCancellationRequested();
            return new TextResponse("ok", ProviderVerdict.Ok, usage);
        });

        var call = Read(Client(tracker, options, [first, second]), stream, cts.Token);
        if (ending == Ending.Answered) await call;
        else await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        // a caller already gone pays for no further attempt
        if (ending == Ending.CancelledBeforeTheNextAttempt) Assert.Equal(0, second.Asked);
        return tracker;
    }

    [Theory]
    [InlineData(Ending.Answered, false, null, 14)]
    [InlineData(Ending.Answered, true, 0.5, 14)]
    [InlineData(Ending.CancelledInFlight, false, null, 7)]
    [InlineData(Ending.CancelledInFlight, false, 0.5, 7)]
    [InlineData(Ending.CancelledInFlight, true, null, 7)]
    [InlineData(Ending.CancelledInFlight, true, 0.5, 7)]
    [InlineData(Ending.CancelledBeforeTheNextAttempt, false, null, 7)]
    [InlineData(Ending.CancelledBeforeTheNextAttempt, true, 0.5, 7)]
    [InlineData(Ending.CancelledInTheBackoff, false, 0.5, 7)]
    [InlineData(Ending.CancelledInTheBackoff, true, null, 7)]
    public async Task A_text_call_settles_what_its_attempts_billed_once_however_it_ends(
        Ending ending, bool stream, double? hold, long tokens)
    {
        var tracker = await LedgerAfter(ending, stream, hold, Seven);

        Assert.Equal(new UsageTotals(tokens, 0, tokens / 7 * 0.125, 1), await tracker.TotalAsync());
        Assert.True(await NothingHeld(tracker));
    }

    [Theory] // "nobody said" is not a call that cost nothing
    [InlineData(Ending.CancelledInFlight, false, null)]
    [InlineData(Ending.CancelledInFlight, true, 0.5)]
    [InlineData(Ending.CancelledBeforeTheNextAttempt, false, 0.5)]
    [InlineData(Ending.CancelledBeforeTheNextAttempt, true, null)]
    public async Task A_text_call_whose_attempts_reported_nothing_records_nothing(Ending ending, bool stream, double? hold)
    {
        var tracker = await LedgerAfter(ending, stream, hold, usage: null);

        Assert.Equal(UsageTotals.Empty, await tracker.TotalAsync());
        Assert.True(await NothingHeld(tracker));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Every_retry_a_cancelled_call_paid_for_is_counted(bool stream)
    {
        var tracker = new InMemoryUsageTracker();
        var options = Options(hold: null);
        options.Routing.Retry(ProviderVerdict.Failed, 1);
        using var cts = new CancellationTokenSource();
        var second = new ActingProvider("second", async ct =>
        {
            await cts.CancelAsync();
            ct.ThrowIfCancellationRequested();
            return new TextResponse("ok", ProviderVerdict.Ok);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Read(Client(tracker, options, [Failing(Seven), second]), stream, cts.Token));

        Assert.Equal(new UsageTotals(14, 0, 0.25, 1), await tracker.TotalAsync());
    }

    /// <summary>An application's own layer that asks a second time when the first answer failed.</summary>
    private sealed class AskingTwice(ITextClient inner) : DelegatingTextClient(inner)
    {
        public override async Task<TextResponse> CompleteAsync(TextRequest req, CancellationToken ct = default)
        {
            var reply = await Inner.CompleteAsync(req, ct);
            return reply.Verdict == ProviderVerdict.Ok ? reply : await Inner.CompleteAsync(req, ct);
        }
    }

    [Theory] // above the budget each ask is a call of its own; beneath it, both are the one call that was cancelled
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_layer_that_asks_twice_is_never_settled_twice_for_one_attempt(bool aboveTheBudget)
    {
        var tracker = new InMemoryUsageTracker();
        var options = Options(hold: 0.25);
        using var cts = new CancellationTokenSource();
        var asked = 0;
        var only = new ActingProvider("first", async ct =>
        {
            if (++asked == 2) await cts.CancelAsync();
            ct.ThrowIfCancellationRequested();
            return new TextResponse("", ProviderVerdict.Failed, Seven);
        });
        ITextClient routed = new TextClient(new TextRouter([only], new DeadHostTracker(), options), options);
        ITextClient client = aboveTheBudget
            ? new AskingTwice(new BudgetedTextClient(routed, tracker, options))
            : new BudgetedTextClient(new AskingTwice(routed), tracker, options);
        var above = new CallSpend(outer: null); // as a tracing layer over both would put there

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.CompleteAsync(Ask() with { Spend = above }, cts.Token));

        Assert.Equal(new UsageTotals(7, 0, 0.125, 1), await tracker.TotalAsync());
        Assert.Equal(Seven, above.Total);
        Assert.True(await NothingHeld(tracker));
    }

    // ---- a stream that has started ----------------------------------------------------------------------

    private static async IAsyncEnumerable<TextChunk> Chunks(params TextChunk[] chunks)
    {
        foreach (var chunk in chunks)
        {
            await Task.Yield();
            yield return chunk;
        }
    }

    private static async IAsyncEnumerable<TextChunk> Breaking(Exception fault, params TextChunk[] chunks)
    {
        await foreach (var chunk in Chunks(chunks)) yield return chunk;
        throw fault;
    }

    [Theory] // a backend may state its running figure with the content; the caller sees it on the terminal alone
    [InlineData(null)]
    [InlineData(0.5)]
    public async Task An_abandoned_stream_settles_the_attempts_before_it_and_its_own_last_figure(double? hold)
    {
        var tracker = new InMemoryUsageTracker();
        var second = Streaming(_ => Chunks(
            TextChunk.Content("a") with { Usage = new TextUsage(4, 1) },
            TextChunk.Content("b") with { Usage = new TextUsage(4, 2) },
            TextChunk.Content("c") with { Usage = new TextUsage(4, 3) },
            TextChunk.Final(new TextUsage(4, 3))));

        await foreach (var chunk in Client(tracker, Options(hold), [Failing(Seven), second]).StreamAsync(Ask()))
        {
            Assert.Null(chunk.Usage);
            if (chunk.Text == "b") break;
        }

        Assert.Equal(new UsageTotals(11, 2, 0.125, 1), await tracker.TotalAsync());
        Assert.True(await NothingHeld(tracker));
    }

    [Fact] // the running figure is replaced by the terminal's, never added to it
    public async Task A_finished_stream_counts_its_running_figure_once()
    {
        var tracker = new InMemoryUsageTracker();
        var second = Streaming(_ => Chunks(
            TextChunk.Content("a") with { Usage = new TextUsage(4, 1) }, TextChunk.Final(new TextUsage(4, 3))));

        await Read(Client(tracker, Options(hold: 0.5), [Failing(Seven), second]), stream: true, default);

        Assert.Equal(new UsageTotals(11, 3, 0.125, 1), await tracker.TotalAsync());
    }

    [Fact]
    public async Task A_stream_that_breaks_carries_the_last_figure_it_stated()
    {
        var tracker = new InMemoryUsageTracker();
        var second = Streaming(_ => Breaking(new IOException("reset"), TextChunk.Content("a") with { Usage = new TextUsage(4, 1) }));

        var chunks = new List<TextChunk>();
        await foreach (var chunk in Client(tracker, Options(hold: null), [Failing(Seven), second]).StreamAsync(Ask())) chunks.Add(chunk);

        Assert.Equal(TextChunkKind.Error, chunks[^1].Kind);
        Assert.Equal(new TextUsage(11, 1, CostUsd: 0.125), chunks[^1].Usage);
        Assert.Equal(new UsageTotals(11, 1, 0.125, 1), await tracker.TotalAsync());
    }

    // ---- inside one attempt -----------------------------------------------------------------------------

    private const string EmptyButBilled =
        """{"choices":[{"message":{"content":""},"finish_reason":"stop"}],"usage":{"prompt_tokens":5,"completion_tokens":1}}""";

    private static StubHttpHandler ThenCancelled(CancellationTokenSource cts, string billed) =>
        new StubHttpHandler().Enqueue(HttpStatusCode.OK, billed).Enqueue(_ =>
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });

    private static HttpModelProvider Http(HttpMessageHandler handler, Action<HttpModelOptions>? configure = null)
    {
        var config = new HttpModelOptions { BaseUrl = "https://api.openai.com", ApiKey = "test-key", Model = "m" };
        configure?.Invoke(config);
        return new HttpModelProvider("second", config, () => new HttpClient(handler, disposeHandler: false),
            new LyntaiOptions { ProviderTimeout = TimeSpan.FromSeconds(30) });
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0.5)]
    public async Task An_HTTP_reply_that_was_sent_again_is_billed_when_the_resend_is_cancelled(double? hold)
    {
        var tracker = new InMemoryUsageTracker();
        using var cts = new CancellationTokenSource();
        var client = Client(tracker, Options(hold), [Failing(Seven), Http(ThenCancelled(cts, EmptyButBilled))]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.CompleteAsync(Ask(), cts.Token));

        Assert.Equal(new UsageTotals(12, 1, 0.125, 1), await tracker.TotalAsync());
        Assert.True(await NothingHeld(tracker));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0.5)]
    public async Task The_batches_before_a_cancelled_one_are_billed(double? hold)
    {
        const string billed = """{"data":[{"index":0,"embedding":[1.0]}],"usage":{"prompt_tokens":2}}""";
        var tracker = new InMemoryUsageTracker();
        using var cts = new CancellationTokenSource();
        var provider = Http(ThenCancelled(cts, billed), c =>
        {
            c.Produces = ProviderKinds.Vector;
            c.BatchSize = 1;
        });
        var router = new ProviderRouterFactory(new DeadHostTracker(), options: Options(hold), tracker: tracker)
            .For<VectorRequest, VectorResponse>([provider], VectorResponse.Failure);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => router.CallAsync(new VectorRequest(["a", "b"], Consumer: "memory"), cts.Token));

        Assert.Equal(new UsageTotals(2, 0, 0, 1), await tracker.TotalAsync("memory"));
        Assert.True(await NothingHeld(tracker));
    }

    /// <summary>A response body that hands over everything it has, then says so and waits to be cancelled.</summary>
    private sealed class StallingBody(string text, Action drained) : Stream
    {
        private byte[]? _rest = Encoding.UTF8.GetBytes(text);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_rest is { } rest)
            {
                _rest = null;
                rest.CopyTo(buffer);
                return rest.Length;
            }
            drained();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return 0;
        }
    }

    private static HttpModelProvider Sse(string body, Action drained) => Http(new StubHttpHandler().Enqueue(_ =>
        new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StallingBody(body, drained)) }));

    [Fact]
    public async Task A_usage_line_read_before_the_cancel_is_billed()
    {
        var tracker = new InMemoryUsageTracker();
        using var cts = new CancellationTokenSource();
        var provider = Sse("""
            data: {"choices":[{"delta":{"content":"a"}}]}

            data: {"choices":[],"usage":{"prompt_tokens":5,"completion_tokens":1}}


            """.ReplaceLineEndings("\n"), cts.Cancel);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Read(Client(tracker, Options(hold: 0.5), [provider]), stream: true, cts.Token));

        Assert.Equal(new UsageTotals(5, 1, 0, 1), await tracker.TotalAsync());
        Assert.True(await NothingHeld(tracker));
    }

    [Theory] // a server that repeats its count on every line, and one whose call is announced after the count was read
    [InlineData("""{"choices":[{"delta":{"content":"a"}}],"usage":{"prompt_tokens":5,"completion_tokens":1}}""")]
    [InlineData("""{"choices":[{"delta":{"tool_calls":[{"index":0,"id":"c","function":{"name":"f","arguments":"{}"}}]},"finish_reason":"tool_calls"}],"usage":{"prompt_tokens":5,"completion_tokens":1}}""")]
    public async Task An_HTTP_stream_left_at_its_first_chunk_is_billed_for_the_count_already_read(string line)
    {
        var tracker = new InMemoryUsageTracker();
        var provider = Sse($"data: {line}\n\ndata: [DONE]\n\n", () => { });

        await foreach (var chunk in Client(tracker, Options(hold: null), [provider]).StreamAsync(Ask()))
        {
            Assert.Null(chunk.Usage);
            break;
        }

        Assert.Equal(new UsageTotals(5, 1, 0, 1), await tracker.TotalAsync());
    }

    /// <summary>A CLI that prints <c>text:…</c> and <c>result:…</c>, the second billing (1, 2) and telling the test.</summary>
    private sealed class ReportingCli(Action? onResult = null) : CliBackendBase
    {
        public override string Id => "cli";
        public override string DefaultCommand => "node";
        public string[] Args { get; init; } = [];
        public override IReadOnlyList<string> BuildCompletionArgs(TextRequest request, IReadOnlyList<string> toolHostArgs) => Args;

        public override CliOutputEvent ParseLine(string line)
        {
            if (line.StartsWith("text:")) return CliOutputEvent.Content(line[5..]);
            if (!line.StartsWith("result:")) return CliOutputEvent.Ignored;
            onResult?.Invoke();
            return CliOutputEvent.Result(line[7..], new TextUsage(1, 2));
        }
    }

    [Fact]
    public async Task A_CLI_stream_cancelled_after_its_result_line_is_billed()
    {
        var tracker = new InMemoryUsageTracker();
        using var cts = new CancellationTokenSource();
        var engine = new CliProviderEngine(new ReportingCli(cts.Cancel),
            new FakeProcessRunner(["text:a", "result:a", "shutting down"]), new LyntaiOptions());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Read(
            Client(tracker, Options(hold: 0.5), [Streaming(ct => engine.StreamAsync(Ask(), ct))]), stream: true, cts.Token));

        Assert.Equal(new UsageTotals(1, 2, 0, 1), await tracker.TotalAsync());
        Assert.True(await NothingHeld(tracker));
    }

    [Fact] // the answer is one content chunk made from the result line, so the figure is known before it is handed over
    public async Task A_CLI_stream_left_at_an_answer_its_result_line_gave_is_billed()
    {
        var tracker = new InMemoryUsageTracker();
        var engine = new CliProviderEngine(new ReportingCli(), new FakeProcessRunner(["result:a"]), new LyntaiOptions());

        await foreach (var _ in Client(tracker, Options(hold: null), [Streaming(ct => engine.StreamAsync(Ask(), ct))]).StreamAsync(Ask())) break;

        Assert.Equal(new UsageTotals(1, 2, 0, 1), await tracker.TotalAsync());
    }

    [Fact] // a CLI that answered and then hung was billed: the timeout's reply carries it, as the streamed fault does
    public async Task A_CLI_stopped_by_the_clock_after_its_result_line_carries_the_usage()
    {
        var runner = new FakeProcessRunner { RunResult = new ProcessResult(-1, "result:a\n", "", ProcessTimeoutKind.Inactivity) };

        var reply = await new CliProviderEngine(new ReportingCli(), runner, new LyntaiOptions()).CompleteAsync(Ask());

        Assert.Equal(ProviderVerdict.Timeout, reply.Verdict);
        Assert.Equal(new TextUsage(1, 2), reply.Usage);
    }

    [Fact]
    public async Task A_buffered_CLI_call_cancelled_after_its_result_line_is_billed()
    {
        using var scratch = new ScratchDir("unanswered-cli");
        var printed = scratch.Combine("printed");
        var tracker = new InMemoryUsageTracker();
        using var cts = new CancellationTokenSource();
        var cli = new ReportingCli
        {
            Args = ["-e", "process.stdout.write('result:a\\n', () => require('fs').writeFileSync(process.argv[1], '')); setTimeout(() => {}, 60000)", printed],
        };
        var engine = new CliProviderEngine(cli, new ProcessRunner(), new LyntaiOptions(), command: "node");
        var client = Client(tracker, Options(hold: 0.5), [new ActingProvider("second", ct => engine.CompleteAsync(Ask(), ct))]);

        var call = client.CompleteAsync(Ask(), cts.Token);
        for (var waited = 0; !File.Exists(printed) && waited < 1500; waited++) await Task.Delay(20);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        Assert.Equal(new UsageTotals(1, 2, 0, 1), await tracker.TotalAsync());
        Assert.True(await NothingHeld(tracker));
    }

    // ---- behind the response cache ----------------------------------------------------------------------

    [Fact]
    public async Task A_cancelled_miss_is_billed_once_stores_nothing_and_a_later_hit_bills_nothing()
    {
        using var cts = new CancellationTokenSource();
        var second = new ActingProvider("second", async ct =>
        {
            if (!cts.IsCancellationRequested) await cts.CancelAsync();
            ct.ThrowIfCancellationRequested();
            return new TextResponse("ok", ProviderVerdict.Ok, Seven);
        });
        var services = new ServiceCollection();
        services.AddLyntai(b => b.AddProvider(_ => Failing(Seven)).AddProvider(_ => second)
            .AddUsageBudget().AddResponseCache().UseDefaultCandidates("first", "second"));
        using var sp = services.BuildServiceProvider();
        var (client, tracker) = (sp.GetRequiredService<ITextClient>(), sp.GetRequiredService<IUsageTracker>());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.CompleteAsync(Ask(), cts.Token));
        Assert.Equal(new UsageTotals(7, 0, 0.125, 1), await tracker.TotalAsync());

        await client.CompleteAsync(Ask());                    // nothing was stored, so the backends are asked again
        Assert.Equal(new UsageTotals(21, 0, 0.375, 2), await tracker.TotalAsync());

        await client.CompleteAsync(Ask());                    // a hit
        Assert.Equal(new UsageTotals(21, 0, 0.375, 2), await tracker.TotalAsync());
        Assert.Equal(2, second.Asked);
    }

    // ---- a ledger that fails ----------------------------------------------------------------------------

    /// <summary>Admits every call and can write none of them down.</summary>
    private sealed class FailingLedger : IReservingUsageTracker
    {
        public int Writes { get; private set; }

        public ValueTask RecordAsync(string consumer, ProviderUsage usage, CancellationToken ct = default) => Fail();
        public ValueTask ReconcileAsync(UsageReservation reservation, ProviderUsage? actual, CancellationToken ct = default) => Fail();
        public ValueTask<UsageTotals> TotalAsync(string? consumer = null, CancellationToken ct = default) => new(UsageTotals.Empty);
        public ValueTask ResetAsync(string? consumer = null, CancellationToken ct = default) => default;
        public ValueTask<UsageReservationResult> ReserveAsync(UsageReservationRequest request, CancellationToken ct = default) =>
            new(new UsageReservationResult(new UsageReservation("h", request.Consumer, request.Amount, request.ExpiresAt)));

        private ValueTask Fail()
        {
            Writes++;
            throw new InvalidOperationException("ledger down");
        }
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(false, 0.5)]
    [InlineData(true, null)]
    [InlineData(true, 0.5)]
    public async Task A_ledger_that_fails_does_not_replace_the_cancel(bool stream, double? hold)
    {
        var ledger = new FailingLedger();
        var log = new CapturingLogger();
        using var cts = new CancellationTokenSource();
        // the second is what the cancel stops: a call with nobody left to ask has its answer already, the failure
        var client = Client(ledger, Options(hold), [Failing(Seven, () => cts.CancelAsync()), Failing(Seven, id: "second")],
            log.For<BudgetedTextClient>());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Read(client, stream, cts.Token));

        Assert.Equal(1, ledger.Writes);
        Assert.Contains(log.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("7"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0.5)]
    public async Task A_ledger_that_fails_does_not_replace_a_routed_calls_cancel(double? hold)
    {
        var ledger = new FailingLedger();
        using var cts = new CancellationTokenSource();
        var provider = Http(ThenCancelled(cts, """{"data":[{"index":0,"embedding":[1.0]}],"usage":{"prompt_tokens":2}}"""), c =>
        {
            c.Produces = ProviderKinds.Vector;
            c.BatchSize = 1;
        });
        var router = new ProviderRouterFactory(new DeadHostTracker(), options: Options(hold), tracker: ledger)
            .For<VectorRequest, VectorResponse>([provider], VectorResponse.Failure);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => router.CallAsync(new VectorRequest(["a", "b"]), cts.Token));

        Assert.Equal(1, ledger.Writes);
    }

    [Fact] // a caller that walks away has no call left to fail
    public async Task A_ledger_that_fails_does_not_throw_out_of_an_abandoned_stream()
    {
        var ledger = new FailingLedger();
        var client = Client(ledger, Options(hold: 0.5), [Streaming(_ => Chunks(TextChunk.Content("a"), TextChunk.Final(Seven)))]);

        await foreach (var _ in client.StreamAsync(Ask())) break;

        Assert.Equal(1, ledger.Writes);
    }

    [Theory] // an answered call is different: spend a cap will never see must be heard
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_ledger_that_fails_on_an_answered_call_is_heard(bool stream)
    {
        var ledger = new FailingLedger();
        var client = Client(ledger, Options(hold: null), [new ActingProvider("second", _ => Task.FromResult(new TextResponse("ok", ProviderVerdict.Ok, Seven)))]);

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => Read(client, stream, default));

        Assert.Equal("ledger down", thrown.Message);
        Assert.Equal(1, ledger.Writes);
    }
}
