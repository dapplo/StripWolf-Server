using System.Globalization;
using Microsoft.Data.Sqlite;
using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Persistence.Migrations;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence;

/// <summary>
/// Work on database files that is not done through an open <see cref="Database"/>: copies for backups, checks before the server opens
/// the file, and the preparation of a restored file (docs/backup.md). Every call opens and closes its own connection.
/// </summary>
public static class DatabaseFiles
{
    /// <summary>The database file name inside the data folder</summary>
    public const string FileName = "stripwolf.db";

    /// <summary>How far the change log jumps ahead on a restore, so that every cursor handed out before (from the backup or after it) is older</summary>
    public const long RestoreCursorJump = 1_000_000_000;

    /// <summary>The <c>meta</c> keys a restore writes: the backup's file name, its time, the time of the restore</summary>
    public const string RestoredFromKey = "backup:restored_from";
    public const string RestoredBackupDateKey = "backup:restored_backup_date";
    public const string RestoredDateKey = "backup:restored_date";

    /// <summary>The <c>meta</c> key of the server version that last opened the file</summary>
    public const string ServerVersionKey = "server_version";

    static DatabaseFiles()
    {
        // the same explicit provider initialization as Database (no reflection lookup under Native AOT)
        SQLitePCL.Batteries_V2.Init();
    }

    /// <summary>The newest schema version this server knows</summary>
    public static int LatestSchemaVersion => MigrationRunner.All[^1].Version;

    /// <summary>The database file and the files SQLite keeps beside it (write-ahead log, shared memory, rollback journal)</summary>
    public static string[] WithCompanions(string file) => [file, file + "-wal", file + "-shm", file + "-journal"];

    /// <summary>
    /// Writes a consistent, compacted copy of <paramref name="source"/> (which may be open and written by the server) to
    /// <paramref name="target"/> with <c>VACUUM INTO</c> on a read-only connection, makes the copy a standalone file (no WAL) and reads
    /// its versions and counts. The copy is not checked again (Robin, 2026-12-16: an integrity_check of the whole copy is far too much
    /// work on a NAS): <c>VACUUM INTO</c> reads every row of the source and writes a new file, so a source it can read through gives a
    /// sound copy; a damaged source throws here. A backup is checked completely before it is restored. Throws
    /// <see cref="SqliteException"/> when the source cannot be read through.
    /// </summary>
    public static DatabaseInspection Snapshot(string source, string target, TimeSpan busyTimeout)
    {
        Copy(source, target, busyTimeout);
        return Inspect(target, full: false, check: false);
    }

    /// <summary>
    /// Writes a consistent, compacted copy of <paramref name="source"/> to <paramref name="target"/> like <see cref="Snapshot"/>, without
    /// checking it: the start of the server copies the database before an upgrade and leaves the slow check to the backup that is
    /// finished in the background (docs/backup.md)
    /// </summary>
    public static void Copy(string source, string target, TimeSpan busyTimeout)
    {
        using (var connection = Open(source, SqliteOpenMode.ReadOnly, busyTimeout))
        {
            using var command = connection.CreateCommand();
            // the copy goes to the target file directly; nothing large is held in memory or in temp files
            command.CommandText = "VACUUM INTO $target";
            command.P("$target", target);
            command.ExecuteNonQuery();
        }
        MakeStandalone(target, busyTimeout);
    }

    /// <summary>Switches a copy of the database file to a rollback journal, so it is one file without a write-ahead log</summary>
    public static void MakeStandalone(string file, TimeSpan busyTimeout)
    {
        using (var copy = Open(file, SqliteOpenMode.ReadWrite, busyTimeout))
        {
            Exec(copy, "PRAGMA journal_mode=DELETE;");
        }
        SqliteConnection.ClearAllPools();
    }

    /// <summary>
    /// Checks a database file that the server does not have open: its structure (<c>quick_check</c>, or the slower and thorough
    /// <c>integrity_check</c> with <paramref name="full"/>), then reads its schema version, server version, change marker and counts.
    /// Never throws for a damaged or foreign file; the problem is in the result. Without <paramref name="check"/> the structure is not
    /// checked (the start of a server with <c>StripWolf:Backup:CheckOnStart</c> off still reads the versions).
    /// </summary>
    public static DatabaseInspection Inspect(string file, bool full, bool check = true)
    {
        long bytes;
        try
        {
            bytes = new FileInfo(file).Length;
        }
        catch (IOException exception)
        {
            return new DatabaseInspection(exception.Message, 0, 0, null, 0, null);
        }
        try
        {
            using var connection = Open(file, SqliteOpenMode.ReadWrite, TimeSpan.FromSeconds(10));
            var problem = check ? CheckStructure(connection, full) : null;
            if (problem is not null)
            {
                return new DatabaseInspection(problem, bytes, 0, null, 0, null);
            }
            if (!TableExists(connection, "schema_version") || !TableExists(connection, "meta"))
            {
                return new DatabaseInspection("not a StripWolf database", bytes, 0, null, 0, null);
            }
            var schema = (int)Scalar(connection, "SELECT COALESCE(MAX(version), 0) FROM schema_version");
            var version = ReadMeta(connection, ServerVersionKey);
            var marker = Scalar(connection, "SELECT COALESCE(MAX(seq), 0) FROM change_log");
            var counts = new DatabaseCounts(
                Scalar(connection, "SELECT COUNT(*) FROM library"),
                Scalar(connection, "SELECT COUNT(*) FROM series"),
                Scalar(connection, "SELECT COUNT(*) FROM book"),
                Scalar(connection, "SELECT COUNT(*) FROM \"user\""),
                Scalar(connection, "SELECT COUNT(*) FROM read_progress"),
                Scalar(connection, "SELECT COUNT(*) FROM collection"),
                Scalar(connection, "SELECT COUNT(*) FROM readlist"));
            return new DatabaseInspection(null, bytes, schema, version, marker, counts);
        }
        catch (SqliteException exception)
        {
            return new DatabaseInspection(exception.Message, bytes, 0, null, 0, null);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }

    /// <summary>The structural check of an open connection: null when it reports ok</summary>
    internal static string? CheckStructure(SqliteConnection connection, bool full)
    {
        using var command = connection.CreateCommand();
        // at most a few messages: a badly damaged file can list thousands
        command.CommandText = full ? "PRAGMA integrity_check(5);" : "PRAGMA quick_check(5);";
        using var reader = command.ExecuteReader();
        var messages = new List<string>();
        while (reader.Read())
        {
            messages.Add(reader.GetString(0));
        }
        return messages is ["ok"] ? null : string.Join("; ", messages);
    }

    /// <summary>
    /// Prepares a restored database file before the server opens it: the change log jumps far ahead and every older cursor is
    /// declared too old, so apps and other servers that sync from this one start over instead of missing what changed after the
    /// backup; unfinished upload sessions are dropped (their temp files are gone or stale); the restore is noted in <c>meta</c>.
    /// </summary>
    public static void PrepareRestored(string file, string backupName, DateTimeOffset backupCreated, DateTimeOffset now)
    {
        using var connection = Open(file, SqliteOpenMode.ReadWrite, TimeSpan.FromSeconds(10));
        Exec(connection, "PRAGMA foreign_keys=ON;");
        using var transaction = connection.BeginTransaction();
        var max = Scalar(connection, "SELECT COALESCE(MAX(seq), 0) FROM change_log", transaction);
        var floor = Math.Max(max, ReadMetaLong(connection, "change_log_min_cursor", transaction)) + RestoreCursorJump;
        var stamp = Db.Ts(now.UtcDateTime);
        // an 'access' entry is never listed to clients; it only carries the sequence forward (AUTOINCREMENT continues after it)
        Run(connection, transaction, "INSERT INTO change_log (seq, kind, entity_id, user_id, deleted, created_date) VALUES ($s, 'access', '', NULL, 0, $t)",
            ("$s", floor), ("$t", stamp));
        WriteMeta(connection, transaction, "change_log_min_cursor", floor.ToString(CultureInfo.InvariantCulture));
        Run(connection, transaction, "DELETE FROM upload");
        WriteMeta(connection, transaction, RestoredFromKey, backupName);
        WriteMeta(connection, transaction, RestoredBackupDateKey, backupCreated.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        WriteMeta(connection, transaction, RestoredDateKey, now.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        transaction.Commit();
        connection.Close();
        SqliteConnection.ClearAllPools();
    }

    private static SqliteConnection Open(string file, SqliteOpenMode mode, TimeSpan busyTimeout)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = file,
            Mode = mode,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            DefaultTimeout = Math.Max(1, (int)busyTimeout.TotalSeconds),
        }.ToString());
        connection.Open();
        Exec(connection, $"PRAGMA busy_timeout={(int)busyTimeout.TotalMilliseconds};");
        return connection;
    }

    private static void Exec(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static void Run(SqliteConnection connection, SqliteTransaction transaction, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.P(name, value);
        }
        command.ExecuteNonQuery();
    }

    private static long Scalar(SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command.ScalarLong();
    }

    private static bool TableExists(SqliteConnection connection, string name)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $n";
        command.P("$n", name);
        return command.ScalarLong() > 0;
    }

    private static string? ReadMeta(SqliteConnection connection, string key, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT value FROM meta WHERE key = $k";
        command.P("$k", key);
        return command.ScalarString();
    }

    private static long ReadMetaLong(SqliteConnection connection, string key, SqliteTransaction transaction) =>
        long.TryParse(ReadMeta(connection, key, transaction), CultureInfo.InvariantCulture, out var value) ? value : 0;

    private static void WriteMeta(SqliteConnection connection, SqliteTransaction transaction, string key, string value) =>
        Run(connection, transaction, "INSERT INTO meta (key, value) VALUES ($k, $v) ON CONFLICT (key) DO UPDATE SET value = excluded.value", ("$k", key), ("$v", value));
}
