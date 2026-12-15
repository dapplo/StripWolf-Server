using System.Text.Json;
using Microsoft.Data.Sqlite;
using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// Syncing from remote servers (docs/remote-sync.md): the remotes (<c>sync_remote</c>), their excluded series
/// (<c>sync_exclusion</c>), the remote books already copied (<c>sync_copied</c>), the run reports (<c>sync_run</c>,
/// <c>sync_run_book</c>, the newest <see cref="KeptRuns"/> kept) and the settings (speed limits in <c>meta</c>, shared libraries in
/// <c>sync_share</c>).
/// </summary>
public sealed class RemoteSyncRepository(Database database) : IRemoteSyncRepository
{
    /// <summary>Runs kept; older reports are deleted when a new run is added</summary>
    public const int KeptRuns = 500;

    /// <summary>Books listed per run (copied, failed or missing); beyond it they are only counted</summary>
    public const int MaxRunBooks = 10_000;

    private const string DownloadKey = "sync_download_bps";
    private const string UploadKey = "sync_upload_bps";

    private const string RemoteColumns = "id, name, kind, url, key_hint, library_id, schedule_hours, excluded_library_ids, created_date, last_modified_date";

    private static SyncRemote ReadRemote(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        Name = r.GetString(1),
        Kind = r.GetString(2),
        Url = r.GetString(3),
        KeyHint = r.GetString(4),
        LibraryId = r.GetString(5),
        ScheduleHours = r.Int(6),
        ExcludedLibraryIds = JsonSerializer.Deserialize(r.GetString(7), DataJsonContext.Default.IReadOnlyListString) ?? [],
        CreatedDate = r.Time(8),
        LastModifiedDate = r.Time(9),
    };

    public Task<List<SyncRemote>> ListRemotesAsync(CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command($"SELECT {RemoteColumns} FROM sync_remote ORDER BY name COLLATE NOCASE, id");
            var list = new List<SyncRemote>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(ReadRemote(reader));
            }
            return list;
        }, cancellationToken);

    public Task<SyncRemote?> GetRemoteAsync(string id, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session => GetRemote(session, id), cancellationToken);

    private static SyncRemote? GetRemote(DbSession session, string id)
    {
        var command = session.Command($"SELECT {RemoteColumns} FROM sync_remote WHERE id = $id");
        command.P("$id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadRemote(reader) : null;
    }

    public Task<byte[]?> GetSealedKeyAsync(string id, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command("SELECT api_key_sealed FROM sync_remote WHERE id = $id");
            command.P("$id", id);
            return command.ExecuteScalar() as byte[];
        }, cancellationToken);

    public Task<SyncRemote> AddRemoteAsync(SyncRemote remote, byte[] sealedKey, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var id = Tsid.New();
            var now = session.Now();
            var insert = session.Command("""
                INSERT INTO sync_remote (id, name, kind, url, api_key_sealed, key_hint, library_id, schedule_hours, excluded_library_ids, created_date, last_modified_date)
                VALUES ($id, $name, $kind, $url, $key, $hint, $lib, $hours, $excluded, $now, $now)
                """);
            insert.P("$id", id).P("$name", remote.Name).P("$kind", remote.Kind).P("$url", remote.Url).P("$key", sealedKey).P("$hint", remote.KeyHint)
                .P("$lib", remote.LibraryId).P("$hours", remote.ScheduleHours).P("$excluded", Db.JsonArray(remote.ExcludedLibraryIds)).P("$now", now);
            insert.ExecuteNonQuery();
            return GetRemote(session, id)!;
        }, cancellationToken);

    public Task<SyncRemote?> UpdateRemoteAsync(SyncRemote remote, byte[]? sealedKey, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var update = session.Command("""
                UPDATE sync_remote SET name = $name, kind = $kind, url = $url, api_key_sealed = COALESCE($key, api_key_sealed),
                    key_hint = CASE WHEN $key IS NULL THEN key_hint ELSE $hint END, library_id = $lib, schedule_hours = $hours,
                    excluded_library_ids = $excluded, last_modified_date = $now
                WHERE id = $id
                """);
            update.P("$id", remote.Id).P("$name", remote.Name).P("$kind", remote.Kind).P("$url", remote.Url).P("$key", sealedKey).P("$hint", remote.KeyHint)
                .P("$lib", remote.LibraryId).P("$hours", remote.ScheduleHours).P("$excluded", Db.JsonArray(remote.ExcludedLibraryIds)).P("$now", session.Now());
            return update.ExecuteNonQuery() == 0 ? null : GetRemote(session, remote.Id);
        }, cancellationToken);

    public Task<bool> DeleteRemoteAsync(string id, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var delete = session.Command("DELETE FROM sync_remote WHERE id = $id");
            delete.P("$id", id);
            return delete.ExecuteNonQuery() > 0;
        }, cancellationToken);

    public Task<List<SyncExclusion>> ListExclusionsAsync(string remoteId, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command("SELECT series_id, title, library_id, created_date FROM sync_exclusion WHERE remote_id = $r ORDER BY title COLLATE NOCASE, series_id");
            command.P("$r", remoteId);
            var list = new List<SyncExclusion>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new SyncExclusion(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.Time(3)));
            }
            return list;
        }, cancellationToken);

    public Task AddExclusionsAsync(string remoteId, IReadOnlyList<SyncExclusion> exclusions, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var now = session.Now();
            foreach (var exclusion in exclusions)
            {
                var insert = session.Command("""
                    INSERT INTO sync_exclusion (remote_id, series_id, title, library_id, created_date) VALUES ($r, $s, $t, $l, $now)
                    ON CONFLICT (remote_id, series_id) DO UPDATE SET title = excluded.title, library_id = excluded.library_id
                    """);
                insert.P("$r", remoteId).P("$s", exclusion.SeriesId).P("$t", exclusion.Title).P("$l", exclusion.LibraryId).P("$now", now);
                insert.ExecuteNonQuery();
            }
        }, cancellationToken);

    public Task RemoveExclusionsAsync(string remoteId, IReadOnlyList<string> seriesIds, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var delete = session.Command("DELETE FROM sync_exclusion WHERE remote_id = $r AND series_id IN (SELECT value FROM json_each($ids))");
            delete.P("$r", remoteId).P("$ids", Db.JsonArray(seriesIds));
            delete.ExecuteNonQuery();
        }, cancellationToken);

    public Task<HashSet<string>> CopiedAsync(string remoteId, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command("SELECT remote_book_id FROM sync_copied WHERE remote_id = $r");
            command.P("$r", remoteId);
            var set = new HashSet<string>(StringComparer.Ordinal);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                set.Add(reader.GetString(0));
            }
            return set;
        }, cancellationToken);

    public Task AddCopiedAsync(string remoteId, string remoteBookId, string fileHash, string? localBookId, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var insert = session.Command("""
                INSERT INTO sync_copied (remote_id, remote_book_id, file_hash, local_book_id, copied_date) VALUES ($r, $b, $h, $l, $now)
                ON CONFLICT (remote_id, remote_book_id) DO UPDATE SET file_hash = excluded.file_hash, local_book_id = excluded.local_book_id, copied_date = excluded.copied_date
                """);
            insert.P("$r", remoteId).P("$b", remoteBookId).P("$h", fileHash).P("$l", localBookId).P("$now", session.Now());
            insert.ExecuteNonQuery();
        }, cancellationToken);

    public Task<LocalBookKeys> LocalBookKeysAsync(CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var keys = new LocalBookKeys(new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
            var command = session.Command("""
                SELECT b.url, b.file_size, b.file_hash, bm.isbn
                FROM book b LEFT JOIN book_metadata bm ON bm.book_id = b.id
                WHERE b.deleted_date IS NULL
                """);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                keys.NamesAndSizes.Add(LocalBookKeys.NameAndSize(Path.GetFileName(reader.GetString(0)), reader.Long(1)));
                if (reader.Str(2) is { Length: > 0 } hash)
                {
                    keys.Hashes.Add(hash);
                }
                if (reader.Str(3) is { Length: > 0 } isbn)
                {
                    keys.Isbns.Add(isbn);
                }
            }
            return keys;
        }, cancellationToken);

    private const string RunColumns = """
        id, remote_id, remote_name, trigger, state, dry_run, queued_date, started_date, ended_date, books_seen, books_present,
        books_excluded, books_missing, books_copied, books_failed, bytes_copied, bytes_missing, error
        """;

    private static SyncRun ReadRun(SqliteDataReader r, DateTime now)
    {
        var started = r.TimeOrNull(7);
        var ended = r.TimeOrNull(8);
        return new SyncRun
        {
            Id = r.GetInt64(0),
            RemoteId = r.GetString(1),
            RemoteName = r.GetString(2),
            Trigger = r.GetString(3),
            State = r.GetString(4),
            DryRun = r.Bool(5),
            QueuedDate = r.Time(6),
            StartedDate = started,
            EndedDate = ended,
            BooksSeen = r.Int(9),
            BooksPresent = r.Int(10),
            BooksExcluded = r.Int(11),
            BooksMissing = r.Int(12),
            BooksCopied = r.Int(13),
            BooksFailed = r.Int(14),
            BytesCopied = r.Long(15),
            BytesMissing = r.Long(16),
            Error = r.StrOrNull(17),
            Seconds = started is { } s ? Math.Round(Math.Max(0, ((ended ?? now) - s).TotalSeconds), 1) : 0,
        };
    }

    public Task<SyncRun> AddRunAsync(SyncRun run, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var insert = session.Command("""
                INSERT INTO sync_run (remote_id, remote_name, trigger, state, dry_run, queued_date) VALUES ($r, $n, $t, $s, $dry, $q)
                RETURNING id
                """);
            var queued = session.Now();
            insert.P("$r", run.RemoteId).P("$n", run.RemoteName).P("$t", run.Trigger).P("$s", run.State).P("$dry", run.DryRun).P("$q", queued);
            var id = insert.ScalarLong();
            var prune = session.Command("DELETE FROM sync_run WHERE id <= $id - $kept");
            prune.P("$id", id).P("$kept", KeptRuns);
            prune.ExecuteNonQuery();
            return run with { Id = id, QueuedDate = queued };
        }, cancellationToken);

    public Task UpdateRunAsync(SyncRun run, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var update = session.Command("""
                UPDATE sync_run SET state = $s, started_date = $start, ended_date = $end, books_seen = $seen, books_present = $present,
                    books_excluded = $excluded, books_missing = $missing, books_copied = $copied, books_failed = $failed,
                    bytes_copied = $bytes, bytes_missing = $bytesMissing, error = $e
                WHERE id = $id
                """);
            update.P("$id", run.Id).P("$s", run.State).P("$start", run.StartedDate).P("$end", run.EndedDate).P("$seen", run.BooksSeen)
                .P("$present", run.BooksPresent).P("$excluded", run.BooksExcluded).P("$missing", run.BooksMissing).P("$copied", run.BooksCopied)
                .P("$failed", run.BooksFailed).P("$bytes", run.BytesCopied).P("$bytesMissing", run.BytesMissing).P("$e", run.Error);
            update.ExecuteNonQuery();
        }, cancellationToken);

    public Task AddRunBooksAsync(long runId, IReadOnlyList<SyncRunBook> books, CancellationToken cancellationToken = default)
    {
        if (books.Count == 0)
        {
            return Task.CompletedTask;
        }
        return database.WriteAsync(session =>
        {
            var count = session.Command("SELECT COALESCE(MAX(position), 0) FROM sync_run_book WHERE run_id = $id");
            count.P("$id", runId);
            var position = count.ScalarLong();
            foreach (var book in books)
            {
                if (position >= MaxRunBooks)
                {
                    break;
                }
                position++;
                var insert = session.Command("""
                    INSERT INTO sync_run_book (run_id, position, remote_book_id, series, name, size, result, error, local_book_id)
                    VALUES ($id, $p, $b, $s, $n, $size, $r, $e, $l)
                    """);
                insert.P("$id", runId).P("$p", position).P("$b", book.RemoteBookId).P("$s", book.Series).P("$n", book.Name).P("$size", book.Size)
                    .P("$r", book.Result).P("$e", book.Error).P("$l", book.LocalBookId);
                insert.ExecuteNonQuery();
            }
        }, cancellationToken);
    }

    public Task<SyncRunPage> ListRunsAsync(string? remoteId, long? before, int size, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command($"""
                SELECT {RunColumns} FROM sync_run
                WHERE id < $before AND ($r IS NULL OR remote_id = $r)
                ORDER BY id DESC LIMIT $size
                """);
            command.P("$before", before ?? long.MaxValue).P("$r", remoteId).P("$size", size + 1);
            var now = session.Now();
            var list = new List<SyncRun>();
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    list.Add(ReadRun(reader, now));
                }
            }
            var more = list.Count > size;
            if (more)
            {
                list.RemoveAt(size);
            }
            return new SyncRunPage(list, more ? list[^1].Id : null);
        }, cancellationToken);

    public Task<SyncRun?> GetRunAsync(long id, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command($"SELECT {RunColumns} FROM sync_run WHERE id = $id");
            command.P("$id", id);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadRun(reader, session.Now()) : null;
        }, cancellationToken);

    public Task<List<SyncRunBook>> RunBooksAsync(long id, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT remote_book_id, series, name, size, result, error, local_book_id FROM sync_run_book WHERE run_id = $id ORDER BY position
                """);
            command.P("$id", id);
            var list = new List<SyncRunBook>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new SyncRunBook(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.Long(3), reader.GetString(4),
                    reader.StrOrNull(5), reader.StrOrNull(6)));
            }
            return list;
        }, cancellationToken);

    public Task<Dictionary<string, SyncRun>> LatestRunsAsync(CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command($"""
                SELECT {RunColumns} FROM sync_run WHERE id IN (SELECT MAX(id) FROM sync_run GROUP BY remote_id)
                """);
            var now = session.Now();
            var runs = new Dictionary<string, SyncRun>(StringComparer.Ordinal);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var run = ReadRun(reader, now);
                runs[run.RemoteId] = run;
            }
            return runs;
        }, cancellationToken);

    public Task<Dictionary<string, DateTime>> LastRealRunStartsAsync(CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT remote_id, MAX(COALESCE(started_date, queued_date)) FROM sync_run WHERE dry_run = 0 GROUP BY remote_id
                """);
            var starts = new Dictionary<string, DateTime>(StringComparer.Ordinal);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                starts[reader.GetString(0)] = reader.Time(1);
            }
            return starts;
        }, cancellationToken);

    public Task<int> CancelInterruptedRunsAsync(string reason, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var update = session.Command($"""
                UPDATE sync_run SET state = '{SyncRunStates.Cancelled}', ended_date = $now, error = COALESCE(error, $reason)
                WHERE state IN ('{SyncRunStates.Queued}', '{SyncRunStates.Running}')
                """);
            update.P("$now", session.Now()).P("$reason", reason);
            return update.ExecuteNonQuery();
        }, cancellationToken);

    public Task<SyncSettings> GetSettingsAsync(CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var shared = new List<string>();
            using (var reader = session.Command("SELECT s.library_id FROM sync_share s JOIN library l ON l.id = s.library_id ORDER BY l.name COLLATE NOCASE").ExecuteReader())
            {
                while (reader.Read())
                {
                    shared.Add(reader.GetString(0));
                }
            }
            return new SyncSettings(MetaLong(session, DownloadKey), MetaLong(session, UploadKey), shared);
        }, cancellationToken);

    private static long MetaLong(DbSession session, string key)
    {
        var command = session.Command("SELECT value FROM meta WHERE key = $k");
        command.P("$k", key);
        return long.TryParse(command.ScalarString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var value) ? Math.Max(0, value) : 0;
    }

    public Task SaveSettingsAsync(SyncSettings settings, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            foreach (var (key, value) in new[] { (DownloadKey, settings.DownloadBytesPerSecond), (UploadKey, settings.UploadBytesPerSecond) })
            {
                var meta = session.Command("INSERT INTO meta (key, value) VALUES ($k, $v) ON CONFLICT (key) DO UPDATE SET value = excluded.value");
                meta.P("$k", key).P("$v", Math.Max(0, value).ToString(System.Globalization.CultureInfo.InvariantCulture));
                meta.ExecuteNonQuery();
            }
            session.Exec("DELETE FROM sync_share");
            var insert = session.Command("INSERT OR IGNORE INTO sync_share (library_id) SELECT id FROM library WHERE id IN (SELECT value FROM json_each($ids))");
            insert.P("$ids", Db.JsonArray(settings.SharedLibraryIds));
            insert.ExecuteNonQuery();
        }, cancellationToken);
}
