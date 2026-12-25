using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Dapper;
using FluentMigrator;
using Microsoft.Data.Sqlite;

namespace Lyntai.Storage.Sqlite.Migrations;

/// <summary>What a database's own record of migrations says about the version that made it, beside the migrations of this assembly.</summary>
internal static class EarlierDatabase
{
    /// <summary>The last migration of the shape a new database starts from. One that holds data and lacks a migration up to here is carried
    /// into a new database (<see cref="SqliteDatabaseImport"/>) and not upgraded where it stands (<c>docs/DECISIONS.md</c> D430). A
    /// migration numbered above this upgrades in place, as one always has.</summary>
    internal const long NewDatabase = 202612250725;

    // every migration of this assembly by its number, with the domain it is tagged with
    private static readonly Dictionary<long, string> Features = Migrations();

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The relational adapters are non-trim by design (reflection-based data access).")]
    private static Dictionary<long, string> Migrations() => typeof(EarlierDatabase).Assembly.GetTypes()
        .Select(t => (Migration: t.GetCustomAttribute<MigrationAttribute>(), Tags: t.GetCustomAttribute<TagsAttribute>()))
        .Where(t => t.Migration is not null)
        .ToDictionary(t => t.Migration!.Version, t => t.Tags!.TagNames.First(n => n != StorageFeatures.AllTag));

    /// <summary>Lyntai's own tables in <paramref name="schema"/>, without the search indexes' and the record of migrations.</summary>
    internal static List<string> Tables(SqliteConnection connection, string schema) => connection.Query<string>("""
        SELECT name FROM pragma_table_list
        WHERE schema = @schema AND type = 'table' AND name LIKE 'lyntai\_%' ESCAPE '\' AND name <> 'lyntai_version_info'
        ORDER BY name
        """, new { schema }).ToList();

    /// <summary>The migrations a database says it has had; null when it is not one of Lyntai's.</summary>
    internal static HashSet<long>? Applied(SqliteConnection connection) =>
        connection.ExecuteScalar<long>("SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'lyntai_version_info'") == 0
            ? null : [.. connection.Query<long>("SELECT Version FROM lyntai_version_info")];

    /// <summary>Whether a later version made it: it has had a migration this assembly does not know.</summary>
    internal static bool IsNewer(HashSet<long> applied) => applied.Any(v => !Features.ContainsKey(v));

    /// <summary>Throws where <paramref name="dbPath"/> is a database an earlier version made and it holds data, and leaves such a file as
    /// it was. A domain the database never had says nothing about its age.</summary>
    internal static void Refuse(string dbPath)
    {
        if (!File.Exists(dbPath) || new FileInfo(dbPath).Length == 0) return;
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            // a read-only connection leaves the files it made beside a database without a journal; any other writes a journal it finds
            // into the database as it closes. Neither may happen to a file that is refused
            DataSource = dbPath, Mode = File.Exists(dbPath + "-wal") ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString());
        connection.Open();
        if (Applied(connection) is not { } applied) return;
        var had = applied.Where(Features.ContainsKey).Select(v => Features[v]).ToHashSet(StringComparer.Ordinal);
        if (Features.All(m => m.Key > NewDatabase || applied.Contains(m.Key) || !had.Contains(m.Value))) return;
        if (Tables(connection, "main").All(t => connection.ExecuteScalar<long>($"SELECT EXISTS (SELECT 1 FROM \"{t}\")") == 0)) return;
        throw new InvalidOperationException(
            $"'{dbPath}' was made by an earlier version of Lyntai and holds data. This version starts from a new database: carry the data "
            + $"over with {nameof(SqliteDatabaseImport)}.{nameof(SqliteDatabaseImport.Run)}(\"{dbPath}\", <a new path>) and use the new file. "
            + "The old one is not changed.");
    }
}
