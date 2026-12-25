using Lyntai.Storage;

namespace Lyntai.Tests.Storage;

/// <summary>Each <see cref="MemoryEviction"/> operation is one method whose newer argument has a default, so the calls a
/// consumer wrote against 3.5.3 compile as they stand and answer as they did.</summary>
public class MemoryEvictionCallShapeTests
{
    private static readonly DateTimeOffset Now = new(2026, 7, 17, 12, 0, 0, TimeSpan.Zero);
    private static readonly MemoryEviction.Row[] Rows = [new(1, Now, Now, null, 5), new(2, Now, Now, null, 5)];

    [Fact]
    public async Task The_released_calls_compile_and_name_no_written_row()
    {
        var one = MemoryEvictionPolicy.CountCap(1);
        using var cts = new CancellationTokenSource();
        CancellationToken fetched = default, deleted = default;
        long[] evicted = [];
        Task<IReadOnlyList<MemoryEviction.Row>> Fetch(CancellationToken c) { fetched = c; return Task.FromResult<IReadOnlyList<MemoryEviction.Row>>(Rows); }
        Task Delete(IReadOnlyList<long> ids, CancellationToken c) { evicted = [.. ids]; deleted = c; return Task.CompletedTask; }

        await MemoryEviction.ApplyAsync(one, Now, Fetch, Delete, cts.Token); // the token by position

        Assert.Equal([1L], evicted);   // a tie goes to the newer id
        Assert.Equal((cts.Token, cts.Token), (fetched, deleted));
        Assert.Equal([2L], MemoryEviction.Survivors(one, Rows, Now));
        Assert.DoesNotContain("@writtenId", MemoryEviction.CapEvictSql(MemoryEvictionMode.Fifo), StringComparison.Ordinal);

        await MemoryEviction.ApplyAsync(one, Now, Fetch, Delete, writtenId: 1);
        Assert.Equal([2L], evicted);   // named, the row just written stays
    }
}
