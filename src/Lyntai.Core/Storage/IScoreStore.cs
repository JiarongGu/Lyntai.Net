using Lyntai.Cortex;

namespace Lyntai.Storage;

/// <summary>Persisted scorer results, grouped by session. A lone surrogate or a U+0000 in a result's text is stored as
/// U+FFFD, and a session id given with one finds the results stored from it.</summary>
public interface IScoreStore
{
    /// <summary>Persist a session's scores — an UPSERT on <c>(session_id, scorer_id)</c>: re-scoring a
    /// session REPLACES that scorer's row rather than accumulating a duplicate.</summary>
    Task SaveAsync(string sessionId, IReadOnlyList<ScoredResult> results, CancellationToken ct = default);

    Task<IReadOnlyList<ScoredResult>> GetAsync(string sessionId, CancellationToken ct = default);

    /// <summary>Cross-session per-scorer aggregate — mean score + count grouped by scorer, for the eval
    /// dashboard. Ordered by scorer id, byte-ordinally on every backend.</summary>
    Task<IReadOnlyList<ScorerAggregate>> AggregateAsync(CancellationToken ct = default);

    /// <summary>Bulk export of every stored <c>(session, scorer, score)</c> — a flat dump for a tuning
    /// dataset. Ordered by session then scorer, byte-ordinally on every backend.</summary>
    Task<IReadOnlyList<ScoreExportEntry>> ExportAsync(CancellationToken ct = default);
}
