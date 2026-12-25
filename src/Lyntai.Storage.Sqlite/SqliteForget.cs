using System.Data.Common;
using Dapper;
using Lyntai.Storage.Relational;

namespace Lyntai.Storage.Sqlite;

/// <summary>A withdrawal's delete, which takes the words out of the database and not only out of reach (<c>docs/DECISIONS.md</c>
/// D428). The connection's <c>secure_delete</c> overwrites the rows; the full-text index only marks a deleted entry and keeps its
/// words until its segments merge, so they are merged here. One transaction: a forget that fails removed nothing.</summary>
internal static class SqliteForget
{
    /// <param name="factory">Opens the connection.</param>
    /// <param name="delete">The delete of the indexed table's rows.</param>
    /// <param name="args">Its parameters.</param>
    /// <param name="index">The full-text table over it.</param>
    /// <param name="ct">Cancellation, which leaves everything as it was.</param>
    public static async Task RunAsync(IDbConnectionFactory factory, string delete, object args, string index, CancellationToken ct)
    {
        await using var conn = await factory.OpenAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        var removed = await conn.ExecuteAsync(new CommandDefinition(delete, args, transaction: tx, cancellationToken: ct)).ConfigureAwait(false);
        if (removed > 0)
            await conn.ExecuteAsync(new CommandDefinition(
                $"INSERT INTO {index}({index}) VALUES('optimize')", transaction: tx, cancellationToken: ct)).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }
}
