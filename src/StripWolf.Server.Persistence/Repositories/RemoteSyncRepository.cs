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

    private const string RemoteColumns = "id, name, kind, url, key_hint, library_id, schedule_hours, keep_in_target, review_all, skip_labels, tag_label, created_date, last_modified_date, sync";

    private static RemoteServer ReadRemote(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        Name = r.GetString(1),
        Kind = r.GetString(2),
        Url = r.GetString(3),
        KeyHint = r.GetString(4),
        LibraryId = r.StrOrNull(5),
        ScheduleHours = r.Int(6),
        KeepInTarget = r.Bool(7),
        ReviewAll = r.Bool(8),
        SkipLabels = JsonSerializer.Deserialize(r.GetString(9), DataJsonContext.Default.IReadOnlyListString) ?? [],
        TagLabel = r.StrOrNull(10),
        CreatedDate = r.Time(11),
        LastModifiedDate = r.Time(12),
        Sync = r.Bool(13),
    };

    public Task<List<RemoteServer>> ListRemotesAsync(CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command($"SELECT {RemoteColumns} FROM sync_remote ORDER BY name COLLATE NOCASE, id");
            var list = new List<RemoteServer>();
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    list.Add(ReadRemote(reader));
                }
            }
            return list.Select(remote => remote with { Libraries = Libraries(session, remote.Id) }).ToList();
        }, cancellationToken);

    public Task<RemoteServer?> GetRemoteAsync(string id, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session => GetRemote(session, id), cancellationToken);

    private static RemoteServer? GetRemote(DbSession session, string id)
    {
        var command = session.Command($"SELECT {RemoteColumns} FROM sync_remote WHERE id = $id");
        command.P("$id", id);
        RemoteServer remote;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read())
            {
                return null;
            }
            remote = ReadRemote(reader);
        }
        return remote with { Libraries = Libraries(session, id) };
    }

    /// <summary>The library mapping of a remote, by name</summary>
    private static List<SyncLibraryMap> Libraries(DbSession session, string remoteId)
    {
        var command = session.Command("""
            SELECT remote_library_id, name, local_library_id, decided FROM sync_remote_library WHERE remote_id = $r ORDER BY name COLLATE NOCASE, remote_library_id
            """);
        command.P("$r", remoteId);
        var list = new List<SyncLibraryMap>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new SyncLibraryMap(reader.GetString(0), reader.GetString(1), reader.StrOrNull(2), reader.Bool(3)));
        }
        return list;
    }

    public Task<byte[]?> GetSealedKeyAsync(string id, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command("SELECT api_key_sealed FROM sync_remote WHERE id = $id");
            command.P("$id", id);
            return command.ExecuteScalar() as byte[];
        }, cancellationToken);

    public Task<RemoteServer> AddRemoteAsync(RemoteServer remote, byte[] sealedKey, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var id = Tsid.New();
            var now = session.Now();
            var insert = session.Command("""
                INSERT INTO sync_remote (id, name, kind, url, api_key_sealed, key_hint, library_id, schedule_hours, keep_in_target, review_all,
                    skip_labels, tag_label, created_date, last_modified_date, sync)
                VALUES ($id, $name, $kind, $url, $key, $hint, $lib, $hours, $keep, $all, $skip, $tag, $now, $now, $sync)
                """);
            Bind(insert, remote).P("$id", id).P("$key", sealedKey).P("$now", now);
            insert.ExecuteNonQuery();
            SaveLibraries(session, id, remote.Libraries);
            return GetRemote(session, id)!;
        }, cancellationToken);

    private static SqliteCommand Bind(SqliteCommand command, RemoteServer remote) =>
        command.P("$name", remote.Name).P("$kind", remote.Kind).P("$url", remote.Url).P("$hint", remote.KeyHint).P("$lib", remote.LibraryId)
            .P("$hours", remote.ScheduleHours).P("$keep", remote.KeepInTarget).P("$all", remote.ReviewAll).P("$skip", Db.JsonArray(remote.SkipLabels))
            .P("$tag", remote.TagLabel).P("$sync", remote.Sync);

    public Task<RemoteServer?> UpdateRemoteAsync(RemoteServer remote, byte[]? sealedKey, bool saveLibraries, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var update = session.Command("""
                UPDATE sync_remote SET name = $name, kind = $kind, url = $url, api_key_sealed = COALESCE($key, api_key_sealed),
                    key_hint = CASE WHEN $key IS NULL THEN key_hint ELSE $hint END, library_id = $lib, schedule_hours = $hours,
                    keep_in_target = $keep, review_all = $all, skip_labels = $skip, tag_label = $tag, sync = $sync, last_modified_date = $now
                WHERE id = $id
                """);
            Bind(update, remote).P("$id", remote.Id).P("$key", sealedKey).P("$now", session.Now());
            if (update.ExecuteNonQuery() == 0)
            {
                return null;
            }
            if (saveLibraries)
            {
                SaveLibraries(session, remote.Id, remote.Libraries);
            }
            return GetRemote(session, remote.Id);
        }, cancellationToken);

    /// <summary>Stores an admin's mapping: every listed library is decided; libraries not listed are forgotten (seen again: new)</summary>
    private static void SaveLibraries(DbSession session, string remoteId, IReadOnlyList<SyncLibraryMap> libraries)
    {
        var delete = session.Command("DELETE FROM sync_remote_library WHERE remote_id = $r");
        delete.P("$r", remoteId);
        delete.ExecuteNonQuery();
        var now = session.Now();
        foreach (var map in libraries)
        {
            var insert = session.Command("""
                INSERT OR IGNORE INTO sync_remote_library (remote_id, remote_library_id, name, local_library_id, decided, first_seen_date)
                VALUES ($r, $id, $name, (SELECT id FROM library WHERE id = $local), 1, $now)
                """);
            insert.P("$r", remoteId).P("$id", map.RemoteLibraryId).P("$name", map.Name).P("$local", map.LocalLibraryId).P("$now", now);
            insert.ExecuteNonQuery();
        }
    }

    public Task<List<SyncLibraryMap>> SeeLibrariesAsync(string remoteId, IReadOnlyList<RemoteLibrary> libraries, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var now = session.Now();
            foreach (var library in libraries)
            {
                var upsert = session.Command("""
                    INSERT INTO sync_remote_library (remote_id, remote_library_id, name, local_library_id, decided, first_seen_date)
                    VALUES ($r, $id, $name, NULL, 0, $now)
                    ON CONFLICT (remote_id, remote_library_id) DO UPDATE SET name = excluded.name
                    """);
                upsert.P("$r", remoteId).P("$id", library.Id).P("$name", library.Name).P("$now", now);
                upsert.ExecuteNonQuery();
            }
            return Libraries(session, remoteId);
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
            using var known = session.Command("SELECT k.file_hash FROM book_known_hash k JOIN book b ON b.id = k.book_id WHERE b.deleted_date IS NULL").ExecuteReader();
            while (known.Read())
            {
                keys.Hashes.Add(known.GetString(0));
            }
            return keys;
        }, cancellationToken);

    public Task<List<LocalBookName>> LocalBookNamesAsync(Func<LocalBookName, bool> keep, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT COALESCE((SELECT r.id FROM book r WHERE r.supersedes_book_id = b.id AND r.deleted_date IS NULL LIMIT 1), b.id),
                    b.library_id, COALESCE(sm.title, s.name), s.name, b.url, COALESCE(bm.title, ''), b.oneshot
                FROM book b JOIN series s ON s.id = b.series_id LEFT JOIN series_metadata sm ON sm.series_id = s.id
                    LEFT JOIN book_metadata bm ON bm.book_id = b.id
                WHERE b.deleted_date IS NULL
                """);
            var list = new List<LocalBookName>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var book = new LocalBookName(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                    Path.GetFileName(reader.GetString(4)), reader.GetString(5), reader.Bool(6));
                if (keep(book))
                {
                    list.Add(book);
                }
            }
            return list;
        }, cancellationToken);

    private const string RunColumns = """
        id, remote_id, remote_name, trigger, state, dry_run, queued_date, started_date, ended_date, books_seen, books_present,
        books_excluded, books_missing, books_copied, books_failed, bytes_copied, bytes_missing, error, books_waiting, series_waiting, new_libraries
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
            BooksWaiting = r.Int(18),
            SeriesWaiting = r.Int(19),
            NewLibraries = JsonSerializer.Deserialize(r.GetString(20), DataJsonContext.Default.IReadOnlyListString) ?? [],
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
                    bytes_copied = $bytes, bytes_missing = $bytesMissing, error = $e, books_waiting = $waiting, series_waiting = $seriesWaiting,
                    new_libraries = $newLibraries
                WHERE id = $id
                """);
            update.P("$id", run.Id).P("$s", run.State).P("$start", run.StartedDate).P("$end", run.EndedDate).P("$seen", run.BooksSeen)
                .P("$present", run.BooksPresent).P("$excluded", run.BooksExcluded).P("$missing", run.BooksMissing).P("$copied", run.BooksCopied)
                .P("$failed", run.BooksFailed).P("$bytes", run.BytesCopied).P("$bytesMissing", run.BytesMissing).P("$e", run.Error)
                .P("$waiting", run.BooksWaiting).P("$seriesWaiting", run.SeriesWaiting).P("$newLibraries", Db.JsonArray(run.NewLibraries));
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

    // ----- placing books: local series, decisions, waiting series -----

    public Task<List<LocalSeriesEntry>> LocalSeriesAsync(CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT s.id, s.library_id, s.name, COALESCE(m.title, s.name), s.url
                FROM series s LEFT JOIN series_metadata m ON m.series_id = s.id
                WHERE s.deleted_date IS NULL AND s.oneshot = 0
                """);
            var list = new List<LocalSeriesEntry>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new LocalSeriesEntry(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4)));
            }
            return list;
        }, cancellationToken);

    public Task<List<SyncPlacement>> ListPlacementsAsync(string remoteId, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT p.series_id, p.title, p.local_series_id, COALESCE(p.local_library_id, s.library_id), p.automatic, COALESCE(m.title, s.name),
                    l.name, p.created_date
                FROM sync_placement p
                LEFT JOIN series s ON s.id = p.local_series_id AND s.deleted_date IS NULL
                LEFT JOIN series_metadata m ON m.series_id = s.id
                LEFT JOIN library l ON l.id = COALESCE(p.local_library_id, s.library_id)
                WHERE p.remote_id = $r AND (s.id IS NOT NULL OR p.local_library_id IS NOT NULL)
                ORDER BY p.title COLLATE NOCASE, p.series_id
                """);
            command.P("$r", remoteId);
            var list = new List<SyncPlacement>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new SyncPlacement(reader.GetString(0), reader.GetString(1), reader.StrOrNull(2), reader.StrOrNull(3), reader.Bool(4),
                    reader.StrOrNull(5), reader.StrOrNull(6), reader.Time(7)));
            }
            return list;
        }, cancellationToken);

    public Task SetPlacementAsync(string remoteId, string seriesId, string title, string? localSeriesId, string? localLibraryId, bool automatic, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            // an automatic placement never overwrites an admin's choice
            var upsert = session.Command("""
                INSERT INTO sync_placement (remote_id, series_id, title, local_series_id, local_library_id, automatic, created_date)
                VALUES ($r, $s, $t, (SELECT id FROM series WHERE id = $ls), (SELECT id FROM library WHERE id = $ll), $auto, $now)
                ON CONFLICT (remote_id, series_id) DO UPDATE SET title = excluded.title, local_series_id = excluded.local_series_id,
                    local_library_id = excluded.local_library_id, automatic = excluded.automatic, created_date = excluded.created_date
                    WHERE excluded.automatic = 0 OR sync_placement.automatic = 1
                """);
            upsert.P("$r", remoteId).P("$s", seriesId).P("$t", title).P("$ls", localSeriesId).P("$ll", localLibraryId).P("$auto", automatic).P("$now", session.Now());
            upsert.ExecuteNonQuery();
            var review = session.Command("DELETE FROM sync_review WHERE remote_id = $r AND series_id = $s");
            review.P("$r", remoteId).P("$s", seriesId);
            review.ExecuteNonQuery();
        }, cancellationToken);

    public Task RemovePlacementsAsync(string remoteId, IReadOnlyList<string> seriesIds, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var delete = session.Command("DELETE FROM sync_placement WHERE remote_id = $r AND series_id IN (SELECT value FROM json_each($ids))");
            delete.P("$r", remoteId).P("$ids", Db.JsonArray(seriesIds));
            delete.ExecuteNonQuery();
        }, cancellationToken);

    public Task<List<SyncReview>> ListReviewsAsync(string remoteId, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT series_id, library_id, title, folder, books, bytes, reason, target_library_id, suggested_series_id, candidates, updated_date
                FROM sync_review WHERE remote_id = $r ORDER BY title COLLATE NOCASE, series_id
                """);
            command.P("$r", remoteId);
            var rows = new List<(SyncReview Review, IReadOnlyList<string> Candidates)>();
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    var candidates = JsonSerializer.Deserialize(reader.GetString(9), DataJsonContext.Default.IReadOnlyListString) ?? [];
                    rows.Add((new SyncReview(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.StrOrNull(3), reader.Int(4), reader.Long(5),
                        reader.GetString(6), reader.GetString(7), reader.StrOrNull(8), [], reader.Time(10)), candidates));
                }
            }
            return rows.Select(row => row.Review with { Candidates = Candidates(session, row.Candidates) }).ToList();
        }, cancellationToken);

    /// <summary>The local series of these ids that still exist, with their library and whether it can take books</summary>
    private static List<SyncCandidate> Candidates(DbSession session, IReadOnlyList<string> seriesIds)
    {
        if (seriesIds.Count == 0)
        {
            return [];
        }
        var command = session.Command("""
            SELECT s.id, COALESCE(m.title, s.name), l.id, l.name, l.writable OR l.write_path IS NOT NULL
            FROM series s JOIN library l ON l.id = s.library_id LEFT JOIN series_metadata m ON m.series_id = s.id
            WHERE s.id IN (SELECT value FROM json_each($ids)) AND s.deleted_date IS NULL
            ORDER BY l.name COLLATE NOCASE, s.id
            """);
        command.P("$ids", Db.JsonArray(seriesIds));
        var list = new List<SyncCandidate>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new SyncCandidate(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.Bool(4)));
        }
        return list;
    }

    public Task ReplaceReviewsAsync(string remoteId, IReadOnlyList<SyncReview> reviews, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var delete = session.Command("DELETE FROM sync_review WHERE remote_id = $r");
            delete.P("$r", remoteId);
            delete.ExecuteNonQuery();
            var now = session.Now();
            foreach (var review in reviews)
            {
                var insert = session.Command("""
                    INSERT OR REPLACE INTO sync_review (remote_id, series_id, library_id, title, folder, books, bytes, reason, target_library_id,
                        suggested_series_id, candidates, updated_date)
                    VALUES ($r, $s, $l, $t, $f, $books, $bytes, $reason, $target, $suggested, $candidates, $now)
                    """);
                insert.P("$r", remoteId).P("$s", review.SeriesId).P("$l", review.LibraryId).P("$t", review.Title).P("$f", review.Folder).P("$books", review.Books)
                    .P("$bytes", review.Bytes).P("$reason", review.Reason).P("$target", review.TargetLibraryId).P("$suggested", review.SuggestedSeriesId)
                    .P("$candidates", Db.JsonArray(review.Candidates.Select(candidate => candidate.Id).ToList())).P("$now", now);
                insert.ExecuteNonQuery();
            }
        }, cancellationToken);

    public Task RemoveReviewsAsync(string remoteId, IReadOnlyList<string> seriesIds, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var delete = session.Command("DELETE FROM sync_review WHERE remote_id = $r AND series_id IN (SELECT value FROM json_each($ids))");
            delete.P("$r", remoteId).P("$ids", Db.JsonArray(seriesIds));
            delete.ExecuteNonQuery();
        }, cancellationToken);

    public Task<Dictionary<string, int>> CountReviewsAsync(CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            using var reader = session.Command("SELECT remote_id, COUNT(*) FROM sync_review GROUP BY remote_id").ExecuteReader();
            while (reader.Read())
            {
                counts[reader.GetString(0)] = reader.Int(1);
            }
            return counts;
        }, cancellationToken);

    public Task<bool> TagNewSeriesAsync(string seriesId, string label, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            // only a series the sync just made (its only book is the copied one): a series that already had books stays as it was
            var insert = session.Command("""
                INSERT OR IGNORE INTO series_sharing_label (series_id, label)
                SELECT id, $l FROM series WHERE id = $s AND (SELECT COUNT(*) FROM book WHERE series_id = $s AND deleted_date IS NULL) <= 1
                """);
            insert.P("$s", seriesId).P("$l", label);
            if (insert.ExecuteNonQuery() == 0)
            {
                return false;
            }
            var touch = session.Command("UPDATE series_metadata SET last_modified_date = $now WHERE series_id = $s");
            touch.P("$now", session.Now()).P("$s", seriesId);
            touch.ExecuteNonQuery();
            Writes.Log(session, ChangeKind.Series, seriesId);
            Writes.LogBooksOfSeries(session, seriesId);
            return true;
        }, cancellationToken);
}
