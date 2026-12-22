using StripWolf.Server.Application.Persistence;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using StripWolf.Server.Persistence.Migrations;
using StripWolf.Server.Persistence.Sql;
using StripWolf.Formats.Naming;

namespace StripWolf.Server.Persistence;

/// <summary>Where and how to open the database</summary>
public sealed record DatabaseOptions
{
    /// <summary>Folder of <c>stripwolf.db</c> (created when missing). Ignored when <see cref="InMemoryName"/> is set.</summary>
    public string DataPath { get; init; } = "./data";

    /// <summary>The database file name inside <see cref="DataPath"/></summary>
    public string FileName { get; init; } = "stripwolf.db";

    /// <summary>For tests: a named shared in-memory database instead of a file (lives while the <see cref="Database"/> is open)</summary>
    public string? InMemoryName { get; init; }

    /// <summary>Maximum concurrent read connections</summary>
    public int MaxReaders { get; init; } = 4;

    /// <summary>Page cache per connection in KiB (SQLite <c>cache_size</c>)</summary>
    public int CacheSizeKib { get; init; } = 4096;

    /// <summary>How long a connection waits for a lock held by another process (SQLite <c>busy_timeout</c>)</summary>
    public TimeSpan BusyTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>The clock for timestamps (tests use a fake one)</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;
}

/// <summary>
/// The SQLite database: one writer connection serialized by an async lock (every write runs in a transaction) and a small
/// pool of read-only connections (WAL lets them read while the writer writes). Migrations run when it opens.
/// Repositories take this in their constructor; register one instance as a singleton.
/// </summary>
public sealed class Database : IDatabaseMaintenance, IDatabaseBackups, IAsyncDisposable, IDisposable
{
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly SemaphoreSlim _readSlots;
    private readonly ConcurrentBag<DbSession> _readers = [];
    private readonly string _connectionString;
    private readonly DatabaseOptions _options;
    private readonly DbSession _writer;
    private bool _disposed;

    // what holds the write lock now and since when (Stopwatch timestamp), and what waits for it: for the stall watchdog's log lines
    private volatile string? _writeHolder;
    private long _writeSince;
    private int _writeWaiting;
    private long _nextRead;
    private readonly ConcurrentDictionary<long, (string Caller, long Since)> _activeReads = new();

    /// <summary>A write that held the lock at least this long raises <see cref="SlowWrite"/></summary>
    public static readonly TimeSpan SlowWriteThreshold = TimeSpan.FromSeconds(5);

    static Database()
    {
        // Explicit provider initialization: Microsoft.Data.Sqlite would otherwise look the bundle up by reflection, which Native AOT trims
        SQLitePCL.Batteries_V2.Init();
    }

    private Database(DatabaseOptions options, string connectionString, SqliteConnection writer)
    {
        _options = options;
        _connectionString = connectionString;
        _readSlots = new SemaphoreSlim(Math.Max(1, options.MaxReaders));
        _writer = new DbSession(writer, this);
        Clock = options.Clock;
    }

    /// <summary>The clock used for every timestamp the repositories write</summary>
    public TimeProvider Clock { get; }

    /// <summary>true for an in-memory database</summary>
    public bool IsInMemory => _options.InMemoryName is not null;

    /// <summary>The database file (its write-ahead log is this plus <c>-wal</c>, <c>-shm</c>); null for an in-memory database</summary>
    public string? FilePath => IsInMemory ? null : Path.GetFullPath(Path.Combine(_options.DataPath, _options.FileName));

    /// <summary>Memory SQLite holds now, over all connections of the process (mostly page caches)</summary>
    public static long NativeMemory => SQLitePCL.raw.sqlite3_memory_used();

    long IDatabaseMaintenance.NativeMemoryUsed => NativeMemory;

    /// <summary>The schema version after the migrations ran</summary>
    public int SchemaVersion { get; private set; }

    /// <summary>Opens (and creates) the database and applies pending migrations</summary>
    public static Task<Database> OpenAsync(DatabaseOptions options, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string connectionString;
        if (options.InMemoryName is { } name)
        {
            connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = name,
                Mode = SqliteOpenMode.Memory,
                Cache = SqliteCacheMode.Shared,
                Pooling = false,
            }.ToString();
        }
        else
        {
            Directory.CreateDirectory(options.DataPath);
            connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(options.DataPath, options.FileName),
                Mode = SqliteOpenMode.ReadWriteCreate,
                Cache = SqliteCacheMode.Private,
                Pooling = false,
                DefaultTimeout = 30,
            }.ToString();
        }

        var writer = new SqliteConnection(connectionString);
        writer.Open();
        var database = new Database(options, connectionString, writer);
        try
        {
            if (options.InMemoryName is null)
            {
                // only takes effect on a new, empty file (before the migration creates the tables); an older file is switched by the
                // first CompactAsync that rebuilds it
                database._writer.Exec("PRAGMA auto_vacuum=INCREMENTAL;");
                database._writer.Exec("PRAGMA journal_mode=WAL;");
                // a checkpoint that resets the WAL cuts it back to this size, so one big write (a scan, a VACUUM) does not keep it large
                database._writer.Exec($"PRAGMA journal_size_limit={WalSizeLimit};");
            }
            database.ConfigureConnection(writer, readOnly: false);
            database.SchemaVersion = MigrationRunner.Apply(database._writer);
            // which server version last opened the file: a different one at the next start means an upgrade (docs/backup.md)
            database._writer.InTransaction(session =>
            {
                session.Command("INSERT INTO meta (key, value) VALUES ($k, $v) ON CONFLICT (key) DO UPDATE SET value = excluded.value")
                    .P("$k", DatabaseFiles.ServerVersionKey).P("$v", StripWolf.Server.Application.ServerVersion.Current).ExecuteNonQuery();
                return true;
            });
            database._writer.Exec("PRAGMA optimize=0x10002;");
        }
        catch
        {
            writer.Dispose();
            throw;
        }
        return Task.FromResult(database);
    }

    private void ConfigureConnection(SqliteConnection connection, bool readOnly)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            $"""
            PRAGMA foreign_keys=ON;
            PRAGMA synchronous=NORMAL;
            PRAGMA busy_timeout={(int)_options.BusyTimeout.TotalMilliseconds};
            PRAGMA cache_size=-{Math.Max(256, _options.CacheSizeKib)};
            PRAGMA temp_store=MEMORY;
            {(readOnly ? "PRAGMA query_only=1;" : "")}
            {(readOnly && IsInMemory ? "PRAGMA read_uncommitted=1;" : "")}
            """;
        command.ExecuteNonQuery();
        // accent- and case-insensitive matching of values without a stored *_key column (file names, author names: ConditionSql)
        connection.CreateFunction("sw_fold", static (string? text) => text is null ? null : TextKey.Fold(text), isDeterministic: true);
    }

    private DbSession OpenReader()
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            connection.Open();
            ConfigureConnection(connection, readOnly: true);
            return new DbSession(connection, this);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Runs <paramref name="work"/> on a pooled read-only connection</summary>
    public async Task<T> ReadAsync<T>(Func<DbSession, T> work, CancellationToken cancellationToken = default,
        [CallerMemberName] string caller = "", [CallerFilePath] string file = "")
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _readSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
        DbSession? session = null;
        var readId = Interlocked.Increment(ref _nextRead);
        _activeReads[readId] = (Name(file, caller), Stopwatch.GetTimestamp());
        try
        {
            if (!_readers.TryTake(out session))
            {
                session = OpenReader();
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (IsInMemory)
            {
                // shared-cache readers see uncommitted data; keep them from overlapping a write in tests
                await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    return work(session);
                }
                finally
                {
                    _writeLock.Release();
                }
            }
            return work(session);
        }
        catch (SqliteException exception) when (NoteDamage(exception))
        {
            throw;
        }
        finally
        {
            if (session is not null)
            {
                if (_disposed)
                {
                    session.Dispose();
                }
                else
                {
                    _readers.Add(session);
                }
            }
            _activeReads.TryRemove(readId, out _);
            _readSlots.Release();
        }
    }

    /// <summary>Runs <paramref name="work"/> on the writer connection inside a transaction (committed when it returns, rolled back when it throws)</summary>
    public async Task<T> WriteAsync<T>(Func<DbSession, T> work, CancellationToken cancellationToken = default,
        [CallerMemberName] string caller = "", [CallerFilePath] string file = "")
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        T result;
        await EnterWriteAsync(Name(file, caller), cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            result = _writer.InTransaction(work);
        }
        catch (SqliteException exception) when (NoteDamage(exception))
        {
            throw;
        }
        finally
        {
            ExitWrite();
        }
        Committed?.Invoke();
        return result;
    }

    /// <summary>
    /// Raised after every committed write transaction, outside the write lock, on the writing thread. Handlers must return at once
    /// (the server's event hub only sets a flag; it reads the change log later and only while someone listens).
    /// </summary>
    public event Action? Committed;

    /// <summary>Runs <paramref name="work"/> on the writer connection inside a transaction</summary>
    public Task WriteAsync(Action<DbSession> work, CancellationToken cancellationToken = default,
        [CallerMemberName] string caller = "", [CallerFilePath] string file = "")
    {
        return WriteAsync(session =>
        {
            work(session);
            return true;
        }, cancellationToken, caller, file);
    }

    /// <summary>
    /// Raised after a write (or maintenance) held the write lock for at least <see cref="SlowWriteThreshold"/>, with what it was
    /// (<c>Repository.Method</c>) and how long; outside the lock. Every other write waited that long.
    /// </summary>
    public event Action<string, TimeSpan>? SlowWrite;

    /// <summary>What holds the write lock now, for how long, and how many writes wait for it; null while nothing writes</summary>
    public (string Holder, TimeSpan Held, int Waiting)? CurrentWrite
    {
        get
        {
            var holder = _writeHolder;
            var since = Interlocked.Read(ref _writeSince);
            return holder is null ? null : (holder, Stopwatch.GetElapsedTime(since), Volatile.Read(ref _writeWaiting));
        }
    }

    /// <summary>The reads that run now (what, and for how long), longest first; at most <see cref="MaxReaders"/> run at once</summary>
    public IReadOnlyList<(string Caller, TimeSpan Running)> ActiveReads =>
        [.. _activeReads.Values.Select(read => (read.Caller, Stopwatch.GetElapsedTime(read.Since))).OrderByDescending(read => read.Item2)];

    /// <summary>How many reads can run at once (others wait for a free connection)</summary>
    public int MaxReaders => Math.Max(1, _options.MaxReaders);

    private async Task EnterWriteAsync(string holder, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _writeWaiting);
        try
        {
            await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _writeWaiting);
        }
        Interlocked.Exchange(ref _writeSince, Stopwatch.GetTimestamp());
        _writeHolder = holder;
    }

    private void ExitWrite()
    {
        var holder = _writeHolder;
        var held = Stopwatch.GetElapsedTime(Interlocked.Read(ref _writeSince));
        _writeHolder = null;
        _writeLock.Release();
        if (holder is not null && held >= SlowWriteThreshold)
        {
            SlowWrite?.Invoke(holder, held);
        }
    }

    /// <summary><c>ScanRepository.SaveAnalysisAsync</c> from the caller's file and member</summary>
    private static string Name(string file, string member)
    {
        var slash = Math.Max(file.LastIndexOf('/'), file.LastIndexOf('\\'));
        var name = file[(slash + 1)..];
        return (name.EndsWith(".cs", StringComparison.Ordinal) ? name[..^3] : name) + "." + member;
    }

    /// <summary>Runs SQLite's <c>PRAGMA optimize</c> and a passive WAL checkpoint (call it now and then, e.g. after a scan)</summary>
    public async Task OptimizeAsync(CancellationToken cancellationToken = default)
    {
        await EnterWriteAsync("Database.Optimize", cancellationToken).ConfigureAwait(false);
        try
        {
            _writer.Exec("PRAGMA optimize;");
            if (!IsInMemory)
            {
                _writer.Exec("PRAGMA wal_checkpoint(PASSIVE);");
            }
        }
        finally
        {
            ExitWrite();
        }
    }

    /// <inheritdoc />
    public DatabaseDamage? Damage { get; private set; }

    /// <summary>
    /// Raised once when the database is first found damaged (SQLite reported it corrupt or not a database), on the thread that found it
    /// </summary>
    public event Action<DatabaseDamage>? Damaged;

    /// <summary>Notes a corrupt-database error (never handles the exception: always false, for use in an exception filter)</summary>
    private bool NoteDamage(SqliteException exception)
    {
        // primary result codes: SQLITE_CORRUPT 11, SQLITE_NOTADB 26 (extended codes carry them in the low byte)
        if ((exception.SqliteErrorCode & 0xFF) is 11 or 26 && Damage is null)
        {
            var damage = new DatabaseDamage(Clock.GetUtcNow(), exception.Message);
            Damage = damage;
            Damaged?.Invoke(damage);
        }
        return false;
    }

    /// <inheritdoc />
    public async Task<DatabaseInspection> SnapshotAsync(string targetFile, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (FilePath is not { } source)
        {
            throw new InvalidOperationException("An in-memory database cannot be backed up");
        }
        // a read slot, so a backup counts against the readers like any long read
        await _readSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => DatabaseFiles.Snapshot(source, targetFile, _options.BusyTimeout), cancellationToken).ConfigureAwait(false);
        }
        catch (SqliteException exception) when (NoteDamage(exception))
        {
            throw;
        }
        finally
        {
            _readSlots.Release();
        }
    }

    /// <inheritdoc />
    public Task<string?> QuickCheckAsync(CancellationToken cancellationToken = default) =>
        ReadAsync(_ =>
        {
            // Not on the pooled connection: FTS5 keeps the layout of the search index per connection and refreshes it when a search
            // starts, but not when the check does. On a connection that searched or checked before the last write, SQLite compares the
            // old layout with the new content and reports "fts5: checksum mismatch" for a sound index. A new connection remembers nothing.
            using var fresh = OpenReader();
            var problem = DatabaseFiles.CheckStructure(fresh.Connection, full: false);
            if (problem is not null && Damage is null)
            {
                Damage = new DatabaseDamage(Clock.GetUtcNow(), problem);
                Damaged?.Invoke(Damage);
            }
            return problem;
        }, cancellationToken);

    /// <inheritdoc />
    public DatabaseInspection InspectFile(string file) => DatabaseFiles.Inspect(file, full: true);

    /// <inheritdoc />
    public DatabaseInspection InspectOwnCopy(string file) => DatabaseFiles.Inspect(file, full: false, check: false);

    /// <inheritdoc />
    public int LatestSchemaVersion => DatabaseFiles.LatestSchemaVersion;

    /// <inheritdoc />
    public Task<RestoreRecord?> LastRestoreAsync(CancellationToken cancellationToken = default) =>
        ReadAsync(session =>
        {
            string? Meta(string key) => session.Command("SELECT value FROM meta WHERE key = $k").P("$k", key).ScalarString();
            var name = Meta(DatabaseFiles.RestoredFromKey);
            if (name is null
                || !DateTimeOffset.TryParse(Meta(DatabaseFiles.RestoredBackupDateKey), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var created)
                || !DateTimeOffset.TryParse(Meta(DatabaseFiles.RestoredDateKey), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var restored))
            {
                return null;
            }
            return new RestoreRecord(name, created, restored);
        }, cancellationToken);

    /// <summary>The meta key of <see cref="LastMaintenanceAsync"/></summary>
    internal const string LastMaintenanceKey = "last_maintenance";

    /// <inheritdoc />
    public Task<DateTimeOffset?> LastMaintenanceAsync(CancellationToken cancellationToken = default) =>
        ReadAsync(session =>
        {
            var value = session.Command("SELECT value FROM meta WHERE key = $k").P("$k", LastMaintenanceKey).ScalarString();
            return DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal,
                out var at) ? at : (DateTimeOffset?)null;
        }, cancellationToken);

    /// <inheritdoc />
    public Task NoteMaintenanceAsync(DateTimeOffset at, CancellationToken cancellationToken = default) =>
        WriteAsync(session =>
        {
            session.Command("INSERT INTO meta (key, value) VALUES ($k, $v) ON CONFLICT (key) DO UPDATE SET value = excluded.value")
                .P("$k", LastMaintenanceKey).P("$v", at.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture))
                .ExecuteNonQuery();
        }, cancellationToken);

    /// <inheritdoc />
    public Task<long> ChangeMarkerAsync(CancellationToken cancellationToken = default) =>
        ReadAsync(session => session.Command("SELECT COALESCE(MAX(seq), 0) FROM change_log").ScalarLong(), cancellationToken);

    /// <summary>The size the WAL file is cut back to after a checkpoint (<c>PRAGMA journal_size_limit</c>)</summary>
    public const long WalSizeLimit = 64L * 1024 * 1024;

    /// <inheritdoc />
    public async Task<DatabaseCompaction> CompactAsync(Func<string, long> availableBytes, double minFreeShare = 0.25, long minFreeBytes = 8 * 1024 * 1024,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsInMemory)
        {
            return new DatabaseCompaction(DatabaseCompactionOutcome.NotNeeded, 0, 0, 0);
        }
        await EnterWriteAsync("Database.Compact", cancellationToken).ConfigureAwait(false);
        try
        {
            var pageSize = Pragma("page_size");
            var pages = Pragma("page_count");
            var free = Pragma("freelist_count");
            var before = pages * pageSize;
            var freeBytes = free * pageSize;
            if (freeBytes < minFreeBytes || freeBytes < before * minFreeShare)
            {
                // the WAL is still cut back, so a cleanup also gives back what a big write left in it
                Checkpoint("TRUNCATE");
                return new DatabaseCompaction(DatabaseCompactionOutcome.NotNeeded, before, before, freeBytes);
            }
            DatabaseCompactionOutcome outcome;
            if (Pragma("auto_vacuum") == 2)
            {
                // moves pages from the end into the free ones and truncates the file; needs no copy and no extra disk space
                _writer.Exec("PRAGMA incremental_vacuum;");
                outcome = DatabaseCompactionOutcome.Incremental;
            }
            else
            {
                // VACUUM writes a copy of the live pages to a temp file, then the whole database through the WAL: both need room for it
                var needed = (pages - free) * pageSize + WalSizeLimit;
                if (availableBytes(Path.GetDirectoryName(FilePath)!) < needed || availableBytes(Path.GetTempPath()) < needed)
                {
                    return new DatabaseCompaction(DatabaseCompactionOutcome.NoDiskSpace, before, before, freeBytes);
                }
                _writer.Exec("PRAGMA auto_vacuum=INCREMENTAL;");
                // the copy goes to a temp file, not into memory (temp_store=MEMORY would hold the whole database in RAM)
                _writer.Exec("PRAGMA temp_store=FILE;");
                try
                {
                    _writer.Exec("VACUUM;");
                }
                finally
                {
                    _writer.Exec("PRAGMA temp_store=MEMORY;");
                }
                outcome = DatabaseCompactionOutcome.Rebuilt;
            }
            Checkpoint("TRUNCATE");
            return new DatabaseCompaction(outcome, before, Pragma("page_count") * pageSize, freeBytes);
        }
        finally
        {
            ExitWrite();
        }
    }

    /// <inheritdoc />
    public Task<DatabaseFileState> FileStateAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsInMemory)
        {
            return Task.FromResult(new DatabaseFileState(0, 0, 0));
        }
        // page_count and freelist_count are read from the database header, which every connection sees current (unlike auto_vacuum)
        return ReadAsync(session =>
        {
            var pageSize = session.Command("PRAGMA page_size;").ScalarLong();
            var pages = session.Command("PRAGMA page_count;").ScalarLong();
            var free = session.Command("PRAGMA freelist_count;").ScalarLong();
            var wal = new FileInfo(FilePath + "-wal");
            return new DatabaseFileState(pages * pageSize, free * pageSize, wal.Exists ? wal.Length : 0);
        }, cancellationToken);
    }

    private long Pragma(string name)
    {
        using var command = _writer.NewCommand($"PRAGMA {name};");
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>A WAL checkpoint; a busy result (a reader still uses old pages) is fine, the next one catches up</summary>
    private void Checkpoint(string mode) => _writer.Exec($"PRAGMA wal_checkpoint({mode});");

    /// <summary>
    /// Gives memory back while the server is idle: closes the idle read connections but one and empties the page cache of that one
    /// and of the writer (<c>PRAGMA shrink_memory</c>). Connections in use are left alone; a later read opens a connection again.
    /// Returns the number of closed connections.
    /// </summary>
    public async Task<int> ReleaseMemoryAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var closed = 0;
        DbSession? kept = null;
        while (_readers.TryTake(out var reader))
        {
            if (kept is null)
            {
                kept = reader;
                continue;
            }
            reader.Dispose();
            closed++;
        }
        if (kept is not null)
        {
            try
            {
                kept.Exec("PRAGMA shrink_memory;");
            }
            finally
            {
                _readers.Add(kept);
            }
        }
        await EnterWriteAsync("Database.ReleaseMemory", cancellationToken).ConfigureAwait(false);
        try
        {
            _writer.Exec("PRAGMA shrink_memory;");
        }
        finally
        {
            ExitWrite();
        }
        return closed;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        // a write still running on another thread (a background task during shutdown) must finish before its connection is
        // closed: closing it under an open transaction throws from SqliteTransaction.Complete. Bounded, so a stuck write cannot
        // hold up the shutdown; the lock is never released again (it is disposed below).
        _writeLock.Wait(TimeSpan.FromSeconds(10));
        while (_readers.TryTake(out var reader))
        {
            reader.Dispose();
        }
        try
        {
            _writer.Exec("PRAGMA optimize;");
        }
        catch (SqliteException)
        {
            // best effort
        }
        _writer.Dispose();
        _writeLock.Dispose();
        _readSlots.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
