using System.Data;
using System.Runtime.InteropServices;
using Dapper;
using Lyntai.Storage.Sqlite.Migrations;
using Microsoft.Data.Sqlite;

namespace Lyntai.Storage.Sqlite;

/// <summary>Carries what an earlier version's database holds into a new one, once, so an application that moves to this version goes on
/// with what it had: every entry under the id it always had, with its metadata, links, corrections and how well it was remembered.
/// <para><b>The old file is only ever read</b>, as bytes, into a copy that is deleted again. <b>The new one appears whole or not at
/// all</b>: it is made in a folder beside its own name and takes that name last, so <c>if (!File.Exists(path))</c> is a safe way to import
/// once. Of several imports into one place one succeeds, and the others throw.</para>
/// <para><b>Nothing is deleted but that folder</b>, which every import makes for itself, <c>&lt;new name&gt;.importing-&lt;random&gt;</c>. One that is
/// killed leaves it, with its copy of the old database. It is in no later import's way, and is yours to delete.</para>
/// <para><b>Stop the application that uses the old file first</b>, so that nothing is written between the copy and the move. On Windows
/// a file somebody has open is refused; other systems do not say.</para></summary>
public static class SqliteDatabaseImport
{
    // kept by triggers on the entries they describe, so copying them would write each twice
    private static readonly HashSet<string> Derived = new(StringComparer.Ordinal) { "lyntai_memory_node_meta" };

    // what means nothing in another database: (table, the rows it is true of, why)
    private static readonly (string Table, string Rows, string Why)[] Behind =
    [
        ("lyntai_job", "status NOT IN ('Succeeded', 'Failed', 'Cancelled', 'Dead')",
            "not finished: in both databases it could run twice. Let the old version finish or cancel it, or enqueue it again"),
        ("lyntai_job_slot", "1", "held by a worker of the old application"),
        ("lyntai_response_cache", "1", "a cache, which fills again"),
        ("lyntai_usage_reservation", "1", "held for a call of the old application"),
    ];

    /// <summary>Make a new database at <paramref name="newPath"/> from the one at <paramref name="oldPath"/>. Runs on the calling thread
    /// and takes as long as copying the file and writing it once more. While it runs it needs about three times the old file's size beside
    /// the new path.</summary>
    /// <param name="oldPath">A database an earlier version made, or this one. With what a crash left in the journal beside it.</param>
    /// <param name="newPath">Where the new one goes. Nothing may be there.</param>
    /// <param name="features">The domains the application uses, as it gives them to <c>UseSqliteStorage</c>.</param>
    /// <param name="ct">Cancellation, honoured between steps; no new database is left.</param>
    /// <returns>What came, and what stayed behind and why. Log it: nobody else says so.</returns>
    /// <exception cref="ArgumentException">A path names an in-memory database, both are one file, one has the name of a file SQLite keeps
    /// beside the other (<c>-wal</c>, <c>-shm</c>, <c>-journal</c>), or no domain is asked for.</exception>
    /// <exception cref="FileNotFoundException">There is no old database.</exception>
    /// <exception cref="IOException">Something is at <paramref name="newPath"/>, or came there meanwhile; a journal of a database that is gone
    /// is beside it; or the old file is in use.</exception>
    /// <exception cref="InvalidDataException">The old file is no Lyntai database, or a newer version made it.</exception>
    public static SqliteImportResult Run(string oldPath, string newPath, StorageFeature features = StorageFeature.All, CancellationToken ct = default)
    {
        SqliteDatabasePath.RequireFile(oldPath, nameof(oldPath));
        SqliteDatabasePath.RequireFile(newPath, nameof(newPath));
        if (features == StorageFeature.None) throw new ArgumentException("No domain is asked for, so there is nothing to import.", nameof(features));
        (oldPath, newPath) = (Path.GetFullPath(oldPath), Path.GetFullPath(newPath));
        // SQLite writes to the files it keeps beside a database and deletes them, so a database with such a name is lost when the other is used
        if (new[] { "", "-wal", "-shm", "-journal" }.Any(s => Same(oldPath + s, newPath) || Same(newPath + s, oldPath)))
            throw new ArgumentException("The new database needs a name of its own: not the old one's, nor one SQLite gives a file beside either.", nameof(newPath));
        if (!File.Exists(oldPath)) throw new FileNotFoundException("There is no database to import.", oldPath);
        RequireFree(newPath);

        ct.ThrowIfCancellationRequested();
        var folder = NewFolder(newPath);
        SqliteImportResult result;
        try
        {
            var (copy, making) = (Path.Combine(folder, "old.db"), Path.Combine(folder, "new.db"));
            Copy(oldPath, copy);
            Check(copy, oldPath);
            ct.ThrowIfCancellationRequested();
            MigrationRunnerService.UpgradeCopy(copy);
            ct.ThrowIfCancellationRequested();
            MigrationRunnerService.MigrateUp(making, features);
            result = Carry(copy, making, ct);
            RequireFree(newPath);
            Publish(making, newPath);
        }
        catch
        {
            Delete(folder);
            throw;
        }
        return result with { NotDeleted = Delete(folder) ? null : folder };
    }

    private static bool Same(string a, string b) =>
        string.Equals(a, b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    // A journal beside the name is read into whatever database takes the name, and that then holds the other's contents and passes SQLite's own
    // check. An empty one, or a -shm, which a reader can leave behind, does nothing: SQLite makes both anew
    private static void RequireFree(string newPath)
    {
        if (Path.Exists(newPath)) throw Taken(newPath);
        foreach (var journal in new[] { newPath + "-wal", newPath + "-journal" })
            if (new FileInfo(journal) is { Exists: true, Length: > 0 })
                throw new IOException($"'{journal}' was left by a database that is gone, and SQLite would read it into the new one. Move it away, or import to another path.");
    }

    private static IOException Taken(string newPath) =>
        new($"'{newPath}' is there already. An import makes a new database and never writes into another.");

    // beside the new database, so that giving it its name is a rename on one file system, and under a name nobody has
    private static string NewFolder(string newPath)
    {
        string folder;
        do folder = $"{newPath}.importing-{Path.GetRandomFileName()}";
        while (Path.Exists(folder));
        return Directory.CreateDirectory(folder).FullName;
    }

    // Never over another file, whoever put it there since. Windows refuses that itself. Elsewhere File.Move looks and then renames, so of two
    // imports at once the later would replace the earlier; a second name for the file is given in one step or refused, and the first goes with
    // the folder. A file system without second names is left with File.Move
    private static void Publish(string making, string newPath)
    {
        try
        {
            if (!OperatingSystem.IsWindows() && Link(making, newPath) == 0) return;
            File.Move(making, newPath);
        }
        catch (IOException) when (Path.Exists(newPath))
        {
            throw Taken(newPath);
        }
    }

    [DllImport("libc", EntryPoint = "link")]
    private static extern int Link([MarshalAs(UnmanagedType.LPUTF8Str)] string file, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    // false when a file of it is still held after a moment, as a virus scanner holds a new one. Not an error: by now the import has
    // succeeded, or failed for a reason of its own
    private static bool Delete(string folder)
    {
        for (var wait = 25; ; wait *= 2)
        {
            try
            {
                Directory.Delete(folder, recursive: true);
                return true;
            }
            catch (DirectoryNotFoundException)
            {
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (wait > 400) return false;
                Thread.Sleep(wait);
            }
        }
    }

    // the bytes and not a backup through SQLite, which opens the file and may write to it or beside it. The journals come too: after a
    // crash they hold what was last committed
    private static void Copy(string from, string to)
    {
        FileStream held;
        try
        {
            held = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (IOException ex)
        {
            throw new IOException($"'{from}' is in use. Stop the application that uses it, then import.", ex);
        }
        using (held)
        {
            Write(held, to);
            foreach (var journal in new[] { "-wal", "-journal" })
                if (File.Exists(from + journal))
                    using (var beside = new FileStream(from + journal, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) Write(beside, to + journal);
        }

        static void Write(FileStream source, string path)
        {
            using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            source.CopyTo(target);
        }
    }

    private static void Check(string copy, string oldPath)
    {
        using var connection = Open(copy);
        HashSet<long>? applied;
        try
        {
            applied = EarlierDatabase.Applied(connection);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 11 or 26)     // damaged, or no database; a full disk is neither
        {
            throw new InvalidDataException($"'{oldPath}' cannot be read as a SQLite database: {ex.Message}", ex);
        }
        if (applied is null) throw new InvalidDataException($"'{oldPath}' holds no Lyntai data.");
        if (EarlierDatabase.IsNewer(applied)) throw new InvalidDataException($"'{oldPath}' was made by a newer version of Lyntai than this one.");
    }

    private static SqliteImportResult Carry(string copy, string making, CancellationToken ct)
    {
        var left = new List<SqliteImportLeft>();
        foreach (var gone in RemoveOrphans(copy)) left.Add(gone);

        var imported = new Dictionary<string, long>(StringComparer.Ordinal);
        using var connection = Open(making, foreignKeys: true);
        connection.Execute("ATTACH DATABASE @copy AS old", new { copy });
        using (var transaction = connection.BeginTransaction())
        {
            long Execute(string sql, object? args = null) => connection.Execute(sql, args, transaction);
            Execute("PRAGMA defer_foreign_keys = ON");       // a table may come before the one it points at
            var tables = EarlierDatabase.Tables(connection, "main");
            foreach (var table in tables.Except(Derived))
            {
                ct.ThrowIfCancellationRequested();
                var columns = string.Join(", ", connection.Query<string>("SELECT name FROM pragma_table_info(@table)", new { table }, transaction).Select(c => $"\"{c}\""));
                var stays = Behind.FirstOrDefault(b => b.Table == table);
                if (stays.Table is not null) Left(table, stays.Rows, stays.Why);
                var rows = Execute($"INSERT INTO main.\"{table}\" ({columns}) SELECT {columns} FROM old.\"{table}\" WHERE NOT ({stays.Rows ?? "0"})");
                if (stays.Rows != "1") imported.Add(table, rows);
            }

            foreach (var table in EarlierDatabase.Tables(connection, "old").Except(tables).Except(Derived)) Left(table, "1", "its domain was not asked for");
            foreach (var table in connection.Query<string>("""
                SELECT name FROM pragma_table_list
                WHERE schema = 'old' AND type IN ('table', 'virtual') AND name NOT LIKE 'lyntai\_%' ESCAPE '\' AND name NOT LIKE 'sqlite\_%' ESCAPE '\'
                """, transaction: transaction).ToList())
                Left(table, "1", "not Lyntai's: the application's own table, which it moves itself");

            // an id handed out once is never handed out again, though its entry was removed: something may still name it. A database
            // with no numbered table keeps no such record
            if (connection.ExecuteScalar<long>("SELECT COUNT(*) FROM main.sqlite_master WHERE name = 'sqlite_sequence'", transaction: transaction) > 0)
            {
                Execute("DELETE FROM main.sqlite_sequence WHERE name IN @names", new { names = imported.Keys });
                Execute("INSERT INTO main.sqlite_sequence (name, seq) SELECT name, seq FROM old.sqlite_sequence WHERE name IN @names", new { names = imported.Keys });
            }
            transaction.Commit();

            void Left(string table, string which, string why)
            {
                var rows = connection.ExecuteScalar<long>($"SELECT COUNT(*) FROM old.\"{table}\" WHERE {which}", transaction: transaction);
                if (rows > 0) left.Add(new(table, rows, why));
            }
        }
        // the file takes its name alone, without its journal, so everything has to be in it. Closing would do that too, and say nothing of a
        // full disk
        if (connection.ExecuteScalar<long>("PRAGMA main.wal_checkpoint(TRUNCATE)") != 0)
            throw new IOException("The new database could not be finished: another program has it open.");
        return new(imported, [.. left.OrderBy(l => l.Name, StringComparer.Ordinal)]);
    }

    // rows that point at an entry already gone, which a host's own connections could leave behind; one can point at another of them
    private static IEnumerable<SqliteImportLeft> RemoveOrphans(string copy)
    {
        var gone = new Dictionary<string, long>(StringComparer.Ordinal);
        using var connection = Open(copy);
        while (connection.Query<(string Table, long Row)>("SELECT DISTINCT \"table\", rowid FROM pragma_foreign_key_check").ToList() is { Count: > 0 } orphans)
        {
            using var transaction = connection.BeginTransaction();
            foreach (var (table, row) in orphans)
                gone[table] = gone.GetValueOrDefault(table) + connection.Execute($"DELETE FROM \"{table}\" WHERE rowid = @row", new { row }, transaction);
            transaction.Commit();
        }
        return gone.Where(g => g.Key.StartsWith("lyntai_", StringComparison.Ordinal))
            .Select(g => new SqliteImportLeft(g.Key, g.Value, "points at an entry that is gone"));
    }

    // no pool, so the files are free again as soon as this is disposed, whatever happened
    private static SqliteConnection Open(string path, bool foreignKeys = false)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, ForeignKeys = foreignKeys }.ToString());
        connection.Open();
        return connection;
    }
}

/// <summary>What <see cref="SqliteDatabaseImport.Run"/> did.</summary>
/// <param name="Imported">How many rows came, by table. The names are for a log: the tables are Lyntai's own and may change.</param>
/// <param name="Left">What stayed behind, by name.</param>
public sealed record SqliteImportResult(IReadOnlyDictionary<string, long> Imported, IReadOnlyList<SqliteImportLeft> Left)
{
    /// <summary>The folder the import worked in, where another program held a file of it and it could not be deleted. It has a copy of the
    /// old database in it, so delete it. Null when it is gone, as it nearly always is.</summary>
    public string? NotDeleted { get; init; }
}

/// <summary>Rows an import left in the old database.</summary>
/// <param name="Name">Their table.</param>
/// <param name="Rows">How many.</param>
/// <param name="Why">Why they stayed, for a person to read.</param>
public sealed record SqliteImportLeft(string Name, long Rows, string Why);
