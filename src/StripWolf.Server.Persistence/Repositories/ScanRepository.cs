using System.Text.Json;
using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;
using StripWolf.Formats.Naming;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// What the scanner and the analyzer write. Each call is one transaction; all of them keep book numbering, series aggregates,
/// read counters, the full-text index and the change log up to date.
/// </summary>
public sealed class ScanRepository(Database database) : IScanRepository
{
    /// <summary>All series of a library (including soft-deleted ones), for diffing with the file system</summary>
    public Task<List<SeriesFileRow>> ListSeriesFilesAsync(string libraryId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("SELECT id, url, name, file_last_modified, deleted_date FROM series WHERE library_id = $l");
            command.P("$l", libraryId);
            var list = new List<SeriesFileRow>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new SeriesFileRow(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.Time(3), !reader.IsDBNull(4)));
            }
            return list;
        }, cancellationToken);
    }

    /// <summary>All books of a library (including soft-deleted ones), for diffing with the file system</summary>
    public Task<List<BookFileRow>> ListBookFilesAsync(string libraryId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT b.id, b.series_id, b.url, b.file_size, b.file_last_modified, b.deleted_date, md.status, b.file_hash
                FROM book b JOIN media md ON md.book_id = b.id WHERE b.library_id = $l
                """);
            command.P("$l", libraryId);
            var list = new List<BookFileRow>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new BookFileRow(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.Long(3), reader.Time(4),
                    !reader.IsDBNull(5), reader.GetString(6), reader.GetString(7)));
            }
            return list;
        }, cancellationToken);
    }

    /// <summary>A series by its path, null when unknown</summary>
    public Task<SeriesFileRow?> FindSeriesByUrlAsync(string libraryId, string url, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("SELECT id, url, name, file_last_modified, deleted_date FROM series WHERE library_id = $l AND url = $u");
            command.P("$l", libraryId).P("$u", url);
            using var reader = command.ExecuteReader();
            return reader.Read() ? new SeriesFileRow(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.Time(3), !reader.IsDBNull(4)) : null;
        }, cancellationToken);
    }

    /// <summary>A book by its path, null when unknown</summary>
    public Task<BookFileRow?> FindBookByUrlAsync(string libraryId, string url, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT b.id, b.series_id, b.url, b.file_size, b.file_last_modified, b.deleted_date, md.status, b.file_hash
                FROM book b JOIN media md ON md.book_id = b.id WHERE b.library_id = $l AND b.url = $u
                """);
            command.P("$l", libraryId).P("$u", url);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new BookFileRow(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.Long(3), reader.Time(4), !reader.IsDBNull(5), reader.GetString(6), reader.GetString(7))
                : null;
        }, cancellationToken);
    }

    /// <summary>
    /// Synchronizes one series folder: creates or updates (and restores) the series, adds/updates/restores its books by path,
    /// soft-deletes its books that are gone, renumbers the books (natural order of names) and refreshes the aggregates.
    /// A book found under a different series' folder before is moved here (same library and path never happens twice).
    /// A changed file (size or modification time) gets media status OUTDATED and an empty hash.
    /// <para>
    /// Moves and renames: with <paramref name="fileGone"/>, a path the library does not know yet is matched with a book of the library
    /// that has the same file size and modification time and whose file is gone (<paramref name="fileGone"/> answers true for its
    /// path; soft-deleted or not yet noticed). That book takes the new path (same id, so read progress, metadata, thumbnails and list
    /// memberships stay; restored when it was soft-deleted) instead of a new book being added. A move keeps size and time (a rename
    /// in the same file system always does). Several candidates: the one with the same file name, else the one whose file vanished
    /// last.
    /// </para>
    /// </summary>
    public Task<SeriesScanResult> ScanSeriesAsync(string libraryId, ScannedSeries series, IReadOnlyList<ScannedBook> books, CancellationToken cancellationToken = default,
        Func<string, bool>? fileGone = null, Func<string, bool>? folderExists = null)
    {
        return database.WriteAsync(session =>
        {
            var now = session.Now();
            // a folder whose books all moved here from one series that has no other books left is that series, renamed or moved
            var adopted = fileGone is null ? null : AdoptMovedSeries(session, libraryId, series, books, fileGone, folderExists);
            var (seriesId, created, seriesChanged) = UpsertSeries(session, libraryId, series, now);
            // nothing changed in the folder (the usual rescan): no renumbering, no aggregates, no writes
            var booksChanged = false;
            var added = new List<string>();
            var changed = new List<string>();
            var restored = new List<string>();
            var movedBooks = new List<string>();
            // the series each book came from when it was another one (moved here, or found under another series' folder before)
            var cameFrom = new Dictionary<string, string>(StringComparer.Ordinal);
            var touchedSeries = new HashSet<string>(StringComparer.Ordinal) { seriesId };
            var seen = new HashSet<string>(StringComparer.Ordinal);

            var find = session.Command("""
                SELECT id, series_id, file_size, file_last_modified, deleted_date, name, oneshot, file_title, file_number, file_number_sort
                FROM book WHERE library_id = $l AND url = $u
                """);
            foreach (var book in books)
            {
                if (!seen.Add(book.Url))
                {
                    continue;
                }
                find.Parameters.Clear();
                find.P("$l", libraryId).P("$u", book.Url);
                string? id = null;
                string? oldSeries = null;
                long size = 0;
                string? modified = null;
                var deleted = false;
                var name = "";
                var oneshot = false;
                FileNaming? naming = null;
                using (var reader = find.ExecuteReader())
                {
                    if (reader.Read())
                    {
                        id = reader.GetString(0);
                        oldSeries = reader.GetString(1);
                        size = reader.GetInt64(2);
                        modified = reader.GetString(3);
                        deleted = !reader.IsDBNull(4);
                        name = reader.GetString(5);
                        oneshot = reader.Bool(6);
                        naming = new FileNaming(reader.StrOrNull(7), reader.StrOrNull(8), reader.IsDBNull(9) ? null : (float)reader.GetDouble(9));
                    }
                }
                var moved = false;
                if (id is null && fileGone is not null && FindMoved(session, libraryId, book, books, fileGone, folderExists) is { } previous)
                {
                    (id, oldSeries, size, modified, deleted, name, oneshot) = previous;
                    naming = FileNamingOf(session, id);
                    moved = true;
                    movedBooks.Add(id);
                }
                if (id is null)
                {
                    added.Add(InsertBook(session, libraryId, seriesId, book, now));
                    booksChanged = true;
                    continue;
                }
                var fileChanged = size != book.FileSize || modified != Db.Ts(book.FileLastModified);
                var newNaming = new FileNaming(book.Title, book.Number, book.NumberSort);
                if (!fileChanged && !moved && !deleted && oldSeries == seriesId && name == book.Name && oneshot == book.Oneshot && naming == newNaming)
                {
                    continue;
                }
                var update = session.Command("""
                    UPDATE book SET library_id = $l, series_id = $s, url = $u, name = $n, file_size = $size, file_last_modified = $m, oneshot = $o, deleted_date = NULL,
                        file_hash = CASE WHEN $changed THEN '' ELSE file_hash END, file_title = $ft, file_number = $fn, file_number_sort = $fs,
                        last_modified_date = $now
                    WHERE id = $id
                    """);
                if (fileChanged)
                {
                    // kept until the file is hashed again: only then it is known whether it is another file (ApplyFileHashAsync)
                    session.Command("""
                        INSERT INTO book_file_write (book_id, content_hash, written_hash) SELECT id, file_hash, file_hash FROM book WHERE id = $id AND file_hash <> ''
                        ON CONFLICT (book_id) DO UPDATE SET content_hash = excluded.content_hash, written_hash = excluded.written_hash WHERE content_hash = ''
                        """).P("$id", id).ExecuteNonQuery();
                }
                update.P("$l", libraryId).P("$s", seriesId).P("$u", book.Url).P("$n", book.Name).P("$size", book.FileSize).P("$m", book.FileLastModified).P("$o", book.Oneshot)
                    .P("$changed", fileChanged).P("$ft", book.Title).P("$fn", book.Number).P("$fs", book.NumberSort).P("$now", now).P("$id", id);
                update.ExecuteNonQuery();
                FollowFileTitle(session, id, [name, naming?.Title], book.Title ?? book.Name, now);
                booksChanged = true;
                if (fileChanged)
                {
                    var media = session.Command("UPDATE media SET status = 'OUTDATED', last_modified_date = $now WHERE book_id = $id AND status <> 'UNKNOWN'");
                    media.P("$now", now).P("$id", id);
                    media.ExecuteNonQuery();
                    changed.Add(id);
                }
                if (deleted)
                {
                    restored.Add(id);
                }
                if (oldSeries != seriesId)
                {
                    touchedSeries.Add(oldSeries!);
                    cameFrom[id] = oldSeries!;
                }
                Writes.IndexBook(session, id);
                Writes.Log(session, ChangeKind.Book, id);
            }

            // books of this series that are gone
            var gone = session.Command("SELECT id, url FROM book WHERE series_id = $s AND deleted_date IS NULL");
            gone.P("$s", seriesId);
            var deletedBooks = new List<string>();
            using (var reader = gone.ExecuteReader())
            {
                while (reader.Read())
                {
                    if (!seen.Contains(reader.GetString(1)))
                    {
                        deletedBooks.Add(reader.GetString(0));
                    }
                }
            }
            SoftDeleteBooks(session, deletedBooks, now);
            if (added.Count > 0)
            {
                // a file the admin decided about before (file_override) keeps that decision when its book row is new
                IgnoreSql.Refresh(session, "b.id IN (SELECT value FROM json_each($ids))", command => command.P("$ids", Db.JsonArray(added)), refreshSeries: false);
            }

            if (cameFrom.Count > 0)
            {
                // labels follow the books: an emptied series hands its labels on, and a new series made only of moved books (a
                // split) gets the labels of the series they came from
                var onlyMoved = created && added.Count == 0 && cameFrom.Count == seen.Count;
                InheritLabels(session, seriesId, cameFrom.Values, onlyMoved, now);
            }

            if (created || seriesChanged || booksChanged || deletedBooks.Count > 0 || adopted is not null)
            {
                foreach (var touched in touchedSeries)
                {
                    SortBooks(session, touched);
                    MetadataWrites.RefreshSeriesAggregates(session, touched);
                }
            }
            if (restored.Count > 0)
            {
                // a restored replacement hides its original again
                SupersedeSql.RefreshOriginalsOf(session, restored);
            }
            return new SeriesScanResult(seriesId, created, added, changed, restored, deletedBooks, movedBooks);
        }, cancellationToken);
    }

    /// <summary>
    /// The book that <paramref name="book"/> (a path the library does not know) was before a move or rename: same library, file size
    /// and modification time, another path whose file is gone and that is not one of the folder's files now. Null when none.
    /// </summary>
    private static (string Id, string SeriesId, long Size, string Modified, bool Deleted, string Name, bool Oneshot)? FindMoved(DbSession session, string libraryId,
        ScannedBook book, IReadOnlyList<ScannedBook> present, Func<string, bool> fileGone, Func<string, bool>? folderExists)
    {
        // books of other libraries only with folderExists, and only from a library whose root is there: an unmounted share must
        // not hand its books to identical copies elsewhere
        var command = session.Command("""
            SELECT b.id, b.series_id, b.file_size, b.file_last_modified, b.deleted_date, b.name, b.oneshot, b.url, b.library_id, l.root, l.unavailable_date
            FROM book b JOIN library l ON l.id = b.library_id
            WHERE b.file_size = $size AND b.file_last_modified = $m AND b.url <> $u AND ($any OR b.library_id = $l)
            ORDER BY b.library_id <> $l, b.deleted_date IS NOT NULL, b.deleted_date DESC
            LIMIT 20
            """);
        command.P("$l", libraryId).P("$size", book.FileSize).P("$m", book.FileLastModified).P("$u", book.Url).P("$any", folderExists is not null);
        var candidates = new List<(string Id, string SeriesId, long Size, string Modified, bool Deleted, string Name, bool Oneshot, string Url)>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                if (reader.GetString(8) != libraryId && (!reader.IsDBNull(10) || !folderExists!(reader.GetString(9))))
                {
                    continue;
                }
                candidates.Add((reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetString(3), !reader.IsDBNull(4), reader.GetString(5),
                    reader.Bool(6), reader.GetString(7)));
            }
        }
        if (candidates.Count == 0)
        {
            return null;
        }
        var fileName = Path.GetFileName(book.Url);
        (string Id, string SeriesId, long Size, string Modified, bool Deleted, string Name, bool Oneshot)? best = null;
        foreach (var candidate in candidates)
        {
            if (present.Any(file => file.Url == candidate.Url) || !fileGone(candidate.Url))
            {
                continue;
            }
            var match = (candidate.Id, candidate.SeriesId, candidate.Size, candidate.Modified, candidate.Deleted, candidate.Name, candidate.Oneshot);
            if (string.Equals(Path.GetFileName(candidate.Url), fileName, StringComparison.Ordinal))
            {
                return match;
            }
            best ??= match;
        }
        return best;
    }

    /// <summary>
    /// A series folder the library does not know yet whose books are all known books found under new paths (moved, see
    /// <see cref="FindMoved"/>, or found in another series' folder before): when the series that holds the most of them has no other
    /// live book, that series takes the new folder (path and library), so it keeps its id, labels, collections, edited metadata and
    /// covers instead of a new series being made. Returns its id, or null when nothing was adopted.
    /// </summary>
    private static string? AdoptMovedSeries(DbSession session, string libraryId, ScannedSeries series, IReadOnlyList<ScannedBook> books,
        Func<string, bool> fileGone, Func<string, bool>? folderExists)
    {
        if (books.Count == 0)
        {
            return null;
        }
        var known = session.Command("SELECT 1 FROM series WHERE library_id = $l AND url = $u");
        known.P("$l", libraryId).P("$u", series.Url);
        if (known.ExecuteScalar() is not null)
        {
            return null;
        }
        var matched = new HashSet<string>(StringComparer.Ordinal);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var find = session.Command("SELECT id, series_id FROM book WHERE library_id = $l AND url = $u");
        foreach (var book in books)
        {
            if (!seen.Add(book.Url))
            {
                continue;
            }
            find.Parameters.Clear();
            find.P("$l", libraryId).P("$u", book.Url);
            string? id = null;
            string? from = null;
            using (var reader = find.ExecuteReader())
            {
                if (reader.Read())
                {
                    (id, from) = (reader.GetString(0), reader.GetString(1));
                }
            }
            if (id is null && FindMoved(session, libraryId, book, books, fileGone, folderExists) is { } previous)
            {
                (id, from) = (previous.Id, previous.SeriesId);
            }
            // a new file, or two paths that would take the same book: a new series, as before
            if (id is null || !matched.Add(id))
            {
                return null;
            }
            counts[from!] = counts.GetValueOrDefault(from!) + 1;
        }
        var oneshot = session.Command("SELECT oneshot FROM series WHERE id = $s");
        var live = session.Command("SELECT id FROM book WHERE series_id = $s AND deleted_date IS NULL");
        foreach (var (candidate, _) in counts.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal))
        {
            oneshot.Parameters.Clear();
            oneshot.P("$s", candidate);
            if (oneshot.ExecuteScalar() is not long flag || flag != 0 != series.Oneshot)
            {
                continue;
            }
            live.Parameters.Clear();
            live.P("$s", candidate);
            var others = false;
            using (var reader = live.ExecuteReader())
            {
                while (reader.Read() && !others)
                {
                    others = !matched.Contains(reader.GetString(0));
                }
            }
            if (others)
            {
                continue;
            }
            var adopt = session.Command("UPDATE series SET library_id = $l, url = $u WHERE id = $s");
            adopt.P("$l", libraryId).P("$u", series.Url).P("$s", candidate);
            adopt.ExecuteNonQuery();
            Writes.Log(session, ChangeKind.Series, candidate);
            return candidate;
        }
        return null;
    }

    /// <summary>
    /// Labels follow books that came into <paramref name="seriesId"/> from other series: every one of those series that has no live
    /// book left hands its labels on (a series merged into another), and with <paramref name="onlyMoved"/> (a new series made only of
    /// such books, a split) all of them do. Labels are never removed here. What users marked the series as goes along the same way.
    /// </summary>
    private static void InheritLabels(DbSession session, string seriesId, IEnumerable<string> sources, bool onlyMoved, DateTime now)
    {
        var copied = 0;
        foreach (var source in sources.Where(source => source != seriesId).Distinct(StringComparer.Ordinal))
        {
            if (!onlyMoved)
            {
                var live = session.Command("SELECT 1 FROM book WHERE series_id = $s AND deleted_date IS NULL LIMIT 1");
                live.P("$s", source);
                if (live.ExecuteScalar() is not null)
                {
                    continue;
                }
            }
            var copy = session.Command("""
                INSERT OR IGNORE INTO series_sharing_label (series_id, label) SELECT $to, label FROM series_sharing_label WHERE series_id = $from
                """);
            copy.P("$to", seriesId).P("$from", source);
            copied += copy.ExecuteNonQuery();
            ReadingMarkSql.CarrySeries(session, source, seriesId);
        }
        if (copied > 0)
        {
            var touch = session.Command("UPDATE series_metadata SET last_modified_date = $now WHERE series_id = $s");
            touch.P("$now", now).P("$s", seriesId);
            touch.ExecuteNonQuery();
            Writes.Log(session, ChangeKind.Series, seriesId);
        }
    }

    /// <summary>Soft-deletes the library's series (and their books) whose path is not in <paramref name="presentSeriesUrls"/>; returns their ids</summary>
    public Task<List<string>> SoftDeleteMissingSeriesAsync(string libraryId, IReadOnlyCollection<string> presentSeriesUrls, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var present = new HashSet<string>(presentSeriesUrls, StringComparer.Ordinal);
            var command = session.Command("SELECT id, url FROM series WHERE library_id = $l AND deleted_date IS NULL");
            command.P("$l", libraryId);
            var ids = new List<string>();
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    if (!present.Contains(reader.GetString(1)))
                    {
                        ids.Add(reader.GetString(0));
                    }
                }
            }
            SoftDeleteSeries(session, ids, session.Now());
            return ids;
        }, cancellationToken);
    }

    /// <summary>Soft-deletes series and all their books</summary>
    public Task SoftDeleteSeriesAsync(IReadOnlyCollection<string> seriesIds, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session => SoftDeleteSeries(session, seriesIds, session.Now()), cancellationToken);
    }

    /// <summary>Soft-deletes books (and refreshes their series)</summary>
    public Task SoftDeleteBooksAsync(IReadOnlyCollection<string> bookIds, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var series = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in bookIds)
            {
                if (Writes.SeriesOfBook(session, id) is { } s)
                {
                    series.Add(s);
                }
            }
            SoftDeleteBooks(session, bookIds, session.Now());
            foreach (var s in series)
            {
                SortBooks(session, s);
                MetadataWrites.RefreshSeriesAggregates(session, s);
            }
        }, cancellationToken);
    }

    /// <summary>Series (with their books) or loose books removed per write transaction when the trash is emptied</summary>
    private const int TrashSeriesBatch = 50;

    private const int TrashBookBatch = 500;

    /// <summary>
    /// Empties the trash of a library (or of all libraries when null): hard-deletes soft-deleted books and series (progress,
    /// thumbnails rows, list memberships go with them). Returns the thumbnail file names to delete from disk. Works in small
    /// transactions (whole series first, then the books left in live series), so a big trash never holds the database's write lock
    /// for long: reading progress and other writes go in between.
    /// </summary>
    public async Task<List<string>> EmptyTrashAsync(string? libraryId, CancellationToken cancellationToken = default)
    {
        var files = new List<string>();
        while (await database.WriteAsync(session => EmptyTrashedSeries(session, libraryId, files), cancellationToken))
        {
        }
        while (await database.WriteAsync(session => EmptyTrashedBooks(session, libraryId, files), cancellationToken))
        {
        }
        return files;
    }

    /// <summary>
    /// Hard-deletes the library's soft-deleted series that hold no book at all, not even a trashed one: all their books went to other
    /// series (one-shots moved into a series folder, books moved between folders), so the trash has nothing of them to give back and
    /// they would only stay as empty places. Labels already followed the books. Returns the thumbnail file names to delete from disk.
    /// </summary>
    public async Task<List<string>> RemoveEmptySeriesAsync(string libraryId, CancellationToken cancellationToken = default)
    {
        var files = new List<string>();
        while (await database.WriteAsync(session => DeleteSeriesBatch(session, """
            SELECT s.id FROM series s WHERE s.library_id = $l AND s.deleted_date IS NOT NULL
                AND NOT EXISTS (SELECT 1 FROM book b WHERE b.series_id = s.id)
            LIMIT $n
            """, libraryId, files, rememberGone: false), cancellationToken))
        {
        }
        return files;
    }

    /// <summary>Deletes up to <see cref="TrashSeriesBatch"/> trashed series with all their books; false when none was left</summary>
    private static bool EmptyTrashedSeries(DbSession session, string? libraryId, List<string> files) => DeleteSeriesBatch(session, """
        SELECT id FROM series WHERE ($l IS NULL OR library_id = $l) AND deleted_date IS NOT NULL LIMIT $n
        """, libraryId, files, rememberGone: true);

    /// <summary>
    /// Hard-deletes up to <see cref="TrashSeriesBatch"/> series chosen by <paramref name="selectSql"/> (parameters <c>$l</c> library,
    /// <c>$n</c> batch size) with all their books; false when none was left. With <paramref name="rememberGone"/> a labelled series
    /// leaves a "gone from disk" record; an emptied series needs none, its labels followed its books.
    /// </summary>
    private static bool DeleteSeriesBatch(DbSession session, string selectSql, string? libraryId, List<string> files, bool rememberGone)
    {
        session.Exec("CREATE TEMP TABLE IF NOT EXISTS trash_batch (id TEXT PRIMARY KEY) WITHOUT ROWID");
        session.Exec("DELETE FROM temp.trash_batch");
        var batch = session.Command("INSERT INTO temp.trash_batch (id) " + selectSql);
        batch.P("$l", libraryId).P("$n", TrashSeriesBatch);
        if (batch.ExecuteNonQuery() == 0)
        {
            return false;
        }
        ReadFileNames(session, """
            SELECT file_name FROM thumbnail WHERE owner_kind = 'series' AND owner_id IN (SELECT id FROM temp.trash_batch)
            UNION ALL
            SELECT t.file_name FROM book b CROSS JOIN thumbnail t ON t.owner_kind = 'book' AND t.owner_id = b.id
            WHERE b.series_id IN (SELECT id FROM temp.trash_batch)
            """, files);
        // labelled series leave a "gone from disk" record (with their books' hashes, so before the books go)
        if (rememberGone)
        {
            GoneSeriesSql.Remember(session, "SELECT id FROM temp.trash_batch", null);
        }
        session.Exec("DELETE FROM book WHERE series_id IN (SELECT id FROM temp.trash_batch)");
        session.Exec("DELETE FROM series WHERE id IN (SELECT id FROM temp.trash_batch)");
        return true;
    }

    /// <summary>
    /// Deletes up to <see cref="TrashBookBatch"/> trashed books of series that stay, and refreshes those series; false when none was left
    /// </summary>
    private static bool EmptyTrashedBooks(DbSession session, string? libraryId, List<string> files)
    {
        session.Exec("CREATE TEMP TABLE IF NOT EXISTS trash_batch (id TEXT PRIMARY KEY) WITHOUT ROWID");
        session.Exec("DELETE FROM temp.trash_batch");
        var batch = session.Command("""
            INSERT INTO temp.trash_batch (id)
            SELECT id FROM book WHERE ($l IS NULL OR library_id = $l) AND deleted_date IS NOT NULL LIMIT $n
            """);
        batch.P("$l", libraryId).P("$n", TrashBookBatch);
        if (batch.ExecuteNonQuery() == 0)
        {
            return false;
        }
        ReadFileNames(session, "SELECT file_name FROM thumbnail WHERE owner_kind = 'book' AND owner_id IN (SELECT id FROM temp.trash_batch)", files);
        var touched = new List<string>();
        using (var reader = session.Command("SELECT DISTINCT series_id FROM book WHERE id IN (SELECT id FROM temp.trash_batch)").ExecuteReader())
        {
            while (reader.Read())
            {
                touched.Add(reader.GetString(0));
            }
        }
        session.Exec("DELETE FROM book WHERE id IN (SELECT id FROM temp.trash_batch)");
        foreach (var s in touched)
        {
            MetadataWrites.RefreshSeriesAggregates(session, s);
        }
        return true;
    }

    private static void ReadFileNames(DbSession session, string sql, List<string> files)
    {
        using var reader = session.Command(sql).ExecuteReader();
        while (reader.Read())
        {
            files.Add(reader.GetString(0));
        }
    }

    /// <summary>Non-deleted books whose media is UNKNOWN or OUTDATED (need analysis), oldest first; all of them unless <paramref name="limit"/> is given</summary>
    public Task<List<string>> ListBooksToAnalyzeAsync(string? libraryId, int limit = int.MaxValue, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT b.id FROM media md JOIN book b ON b.id = md.book_id
                WHERE md.status IN ('UNKNOWN', 'OUTDATED') AND b.deleted_date IS NULL AND ($l IS NULL OR b.library_id = $l)
                ORDER BY b.created_date LIMIT $n
                """);
            command.P("$l", libraryId).P("$n", limit);
            var list = new List<string>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(reader.GetString(0));
            }
            return list;
        }, cancellationToken);
    }

    /// <summary>
    /// Stores the result of analyzing a book (media and pages); null when the book does not exist, or with
    /// <paramref name="onlyIfPending"/> when its media is no longer UNKNOWN or OUTDATED (a failure recorded after the analysis was
    /// stored must not replace it)
    /// </summary>
    public Task<SavedAnalysis?> SaveAnalysisAsync(string bookId, MediaAnalysis analysis, CancellationToken cancellationToken = default, bool onlyIfPending = false)
    {
        return database.WriteAsync(session =>
        {
            var now = session.Now();
            var media = session.Command("""
                UPDATE media SET status = $status, media_type = $type, page_count = $count, comment = $comment, comment_detail = $detail, content_samples = $samples,
                    epub_divina_compatible = $divina, epub_is_kepub = $kepub, content_kind = $kind, solid = $solid, page_crcs = 1, panels_read = 1, last_modified_date = $now
                WHERE book_id = $b AND (NOT $pending OR status IN ('UNKNOWN', 'OUTDATED'))
                """);
            media.P("$pending", onlyIfPending).P("$status", analysis.Status).P("$type", analysis.MediaType).P("$count", analysis.Pages.Count).P("$comment", analysis.Comment)
                .P("$detail", Truncate(analysis.Detail, MaxDetailLength))
                .P("$samples", analysis.ContentSamples is { } samples ? JsonSerializer.Serialize(samples, DataJsonContext.Default.IReadOnlyListContentSample) : null)
                .P("$divina", analysis.EpubDivinaCompatible).P("$kepub", analysis.EpubIsKepub).P("$kind", analysis.ContentKind).P("$solid", analysis.Solid).P("$now", now).P("$b", bookId);
            if (media.ExecuteNonQuery() == 0)
            {
                return null;
            }
            // page hashes are read only for repeated pages (docs/architecture.md, "Repeated pages"): a page with the same CRC-32 and
            // size as before keeps its hash, so a new analysis of an unchanged page does not read it again
            var hashes = new Dictionary<(long Crc, long Size), string>();
            var known = session.Command($"SELECT crc32, file_size, file_hash FROM media_page WHERE book_key = {PageSql.BookKey("$b")} AND file_hash <> '' AND crc32 IS NOT NULL AND file_size IS NOT NULL");
            known.P("$b", bookId);
            using (var reader = known.ExecuteReader())
            {
                while (reader.Read())
                {
                    hashes.TryAdd((reader.GetInt64(0), reader.GetInt64(1)), reader.GetString(2));
                }
            }
            // panels a person or the detection made stay with their page, found again by checksum or name (docs/panels.md)
            var keptPanels = PagePanelWrites.TakeKept(session, bookId);
            var keptEdits = PageEditWrites.TakeKept(session, bookId);
            var delete = session.Command($"DELETE FROM media_page WHERE book_key = {PageSql.BookKey("$b")}");
            delete.P("$b", bookId);
            delete.ExecuteNonQuery();
            var insert = session.Command($"""
                INSERT INTO media_page (book_key, number, file_name, media_type, width, height, file_size, file_hash, crc32, page_type, double_page, bookmark)
                VALUES ({PageSql.BookKey("$b")}, $n, $f, $t, $w, $h, $s, $hash, $crc, $type, $double, $bookmark)
                """);
            var number = 1;
            var identified = PageSql.IdentifiedPages(analysis.Pages);
            foreach (var page in analysis.Pages)
            {
                var hash = page.FileHash.Length == 0 && page.Crc32 is { } crc && page.FileSize is { } size ? hashes.GetValueOrDefault((crc, size), "") : page.FileHash;
                insert.Parameters.Clear();
                insert.P("$b", bookId).P("$n", number++).P("$f", identified.Contains(page) || page.FileName.Length == 0 ? null : page.FileName).P("$t", PageSql.MediaTypeValue(page.MediaType)).P("$w", page.Width).P("$h", page.Height)
                    .P("$s", page.FileSize).P("$hash", hash).P("$crc", page.Crc32 is { } value ? (long?)value : null).P("$type", page.PageType)
                    .P("$double", page.DoublePage).P("$bookmark", page.Bookmark);
                insert.ExecuteNonQuery();
            }
            PagePanelWrites.Restore(session, bookId, analysis.Pages, keptPanels, now);
            PageEditWrites.Restore(session, bookId, analysis.Pages, keptEdits, now);
            Touch(session, bookId, now);
            // a text book, an unreadable or encrypted file leaves the catalogue (or comes back after a fix)
            var refreshed = IgnoreSql.Refresh(session, "b.id = $b", command => command.P("$b", bookId));
            if (Writes.SeriesOfBook(session, bookId) is { } seriesId && !refreshed.Contains(seriesId))
            {
                // progress pages may now be out of range; counts stay valid. The series DTO does not embed media.
                Writes.Log(session, ChangeKind.Series, seriesId);
            }
            var reason = session.Command("SELECT ignored_reason FROM book WHERE id = $b");
            reason.P("$b", bookId);
            return new SavedAnalysis(reason.ScalarString());
        }, cancellationToken);
    }

    /// <summary>
    /// Applies ComicInfo's page information to the stored pages of a book (metadata refresh without a new analysis): every page's
    /// type, double page and bookmark are replaced (pages not listed are cleared); declared dimensions only fill unknown ones.
    /// Returns the cover page (<see cref="CoverPageSql.CoverPage"/>) before and after, so the host can regenerate the cover.
    /// </summary>
    public Task<PageMetadataResult> ApplyPageMetadataAsync(string bookId, IReadOnlyList<PageMetadataInput> pages, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var exists = session.Command("SELECT 1 FROM media WHERE book_id = $b");
            exists.P("$b", bookId);
            if (exists.ExecuteScalar() is null)
            {
                return new PageMetadataResult(false, 1, 1);
            }
            var before = CoverPage(session, bookId);
            var clear = session.Command($"UPDATE media_page SET page_type = NULL, double_page = 0, bookmark = NULL WHERE book_key = {PageSql.BookKey("$b")}");
            clear.P("$b", bookId);
            clear.ExecuteNonQuery();
            var update = session.Command($"""
                UPDATE media_page SET page_type = $type, double_page = $double, bookmark = $bookmark,
                    width = COALESCE(width, $w), height = COALESCE(height, $h)
                WHERE book_key = {PageSql.BookKey("$b")} AND number = $n
                """);
            foreach (var page in pages)
            {
                update.Parameters.Clear();
                update.P("$type", page.PageType).P("$double", page.DoublePage).P("$bookmark", page.Bookmark).P("$w", page.Width).P("$h", page.Height)
                    .P("$b", bookId).P("$n", page.Number);
                update.ExecuteNonQuery();
            }
            // the page types a person set win over ComicInfo's (docs/panels.md)
            PageEditWrites.Apply(session, bookId);
            var after = CoverPage(session, bookId);
            Touch(session, bookId, session.Now());
            return new PageMetadataResult(true, before, after);
        }, cancellationToken);
    }

    /// <summary>
    /// Replaces the ComicInfo values of a book that Komga's metadata does not hold (<see cref="ComicInfoInput"/>); null removes them
    /// (the file has no ComicInfo.xml, or the library does not import it). false when the book does not exist.
    /// </summary>
    public Task<bool> SaveComicInfoAsync(string bookId, ComicInfoInput? input, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            if (Writes.SeriesOfBook(session, bookId) is null)
            {
                return false;
            }
            var now = session.Now();
            var find = session.Command("SELECT created_date FROM book_comicinfo WHERE book_id = $b");
            find.P("$b", bookId);
            var created = find.ScalarString();
            foreach (var table in ComicInfoListTables)
            {
                var deleteList = session.Command($"DELETE FROM {table} WHERE book_id = $b");
                deleteList.P("$b", bookId);
                deleteList.ExecuteNonQuery();
            }
            var delete = session.Command("DELETE FROM book_comicinfo WHERE book_id = $b");
            delete.P("$b", bookId);
            delete.ExecuteNonQuery();
            if (input is not null)
            {
                var insert = session.Command("""
                    INSERT INTO book_comicinfo (book_id, series, volume, count, alternate_series, alternate_number, alternate_count, story_arc, story_arc_number,
                        series_group, imprint, format, notes, scan_information, review, community_rating, black_and_white, manga, age_rating, language_iso,
                        gtin, main_character_or_team, page_count, created_date, last_modified_date)
                    VALUES ($b, $series, $volume, $count, $altSeries, $altNumber, $altCount, $arc, $arcNumber,
                        $group, $imprint, $format, $notes, $scan, $review, $rating, $bw, $manga, $age, $lang,
                        $gtin, $main, $pages, COALESCE($created, $now), $now)
                    """);
                insert.P("$b", bookId).P("$series", input.Series).P("$volume", input.Volume).P("$count", input.Count)
                    .P("$altSeries", input.AlternateSeries).P("$altNumber", input.AlternateNumber).P("$altCount", input.AlternateCount)
                    .P("$arc", input.StoryArc).P("$arcNumber", input.StoryArcNumber).P("$group", input.SeriesGroup).P("$imprint", input.Imprint)
                    .P("$format", input.Format).P("$notes", input.Notes).P("$scan", input.ScanInformation).P("$review", input.Review)
                    .P("$rating", input.CommunityRating is { } rating ? (double?)(double)rating : null).P("$bw", input.BlackAndWhite).P("$manga", input.Manga)
                    .P("$age", input.AgeRating).P("$lang", input.LanguageIso).P("$gtin", input.Gtin).P("$main", input.MainCharacterOrTeam)
                    .P("$pages", input.PageCount).P("$created", created).P("$now", now);
                insert.ExecuteNonQuery();
                InsertNames(session, "book_character", bookId, input.Characters);
                InsertNames(session, "book_team", bookId, input.Teams);
                InsertNames(session, "book_location", bookId, input.Locations);
            }
            Writes.SetGtin(session, bookId, IsbnSources.ComicInfo, input?.Gtin);
            Touch(session, bookId, now);
            Writes.IndexBook(session, bookId);
            return true;
        }, cancellationToken);
    }

    /// <summary>A media detail is a few lines for an admin; a book with hundreds of broken pages must not store a novel</summary>
    private const int MaxDetailLength = 4000;

    private static string? Truncate(string? text, int length) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Length <= length ? text : text[..(length - 1)] + "…";

    private static readonly string[] ComicInfoListTables = ["book_character", "book_team", "book_location"];

    private static void InsertNames(DbSession session, string table, string bookId, IReadOnlyList<string> names)
    {
        // table is one of ComicInfoListTables (never user input)
        var insert = session.Command($"INSERT INTO {table} (book_id, position, name) VALUES ($b, $p, $n)");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var position = 0;
        foreach (var name in names)
        {
            var trimmed = name.Trim();
            if (trimmed.Length == 0 || !seen.Add(trimmed))
            {
                continue;
            }
            insert.Parameters.Clear();
            insert.P("$b", bookId).P("$p", position++).P("$n", trimmed);
            insert.ExecuteNonQuery();
        }
    }

    internal static int CoverPage(DbSession session, string bookId)
    {
        var command = session.Command($"SELECT {CoverPageSql.CoverPage(PageSql.BookKey("$b"))}");
        command.P("$b", bookId);
        return command.ExecuteScalar() is long number ? (int)number : 1;
    }

    /// <summary>
    /// Stores the file hash (XXH128 hex) of a book; when a "gone from disk" record holds that hash, the book's series gets the
    /// record's labels back and the record goes. A file the server wrote into itself (<c>book_file_write</c>), and every version the book
    /// is known by (<c>book_known_hash</c>), keeps the book's hash; any other hash means someone else put another file there, and the
    /// record of the write and the known hashes go.
    /// </summary>
    public Task<bool> ApplyFileHashAsync(string bookId, string fileHash, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var written = session.Command("SELECT content_hash, written_hash FROM book_file_write WHERE book_id = $b AND content_hash <> ''");
            written.P("$b", bookId);
            string? content = null, writtenHash = null;
            using (var reader = written.ExecuteReader())
            {
                if (reader.Read())
                {
                    (content, writtenHash) = (reader.GetString(0), reader.GetString(1));
                }
            }
            if (content is not null)
            {
                var same = writtenHash == fileHash || content == fileHash
                    || session.Command("SELECT COUNT(*) FROM book_known_hash WHERE book_id = $b AND file_hash = $h").P("$b", bookId).P("$h", fileHash).ScalarLong() > 0;
                if (same)
                {
                    if (writtenHash != fileHash)
                    {
                        session.Command("UPDATE book_file_write SET written_hash = $h WHERE book_id = $b").P("$b", bookId).P("$h", fileHash).ExecuteNonQuery();
                    }
                    fileHash = content;
                }
                else
                {
                    session.Command("DELETE FROM book_file_write WHERE book_id = $b").P("$b", bookId).ExecuteNonQuery();
                    session.Command("DELETE FROM book_known_hash WHERE book_id = $b").P("$b", bookId).ExecuteNonQuery();
                }
            }
            var command = session.Command("UPDATE book SET file_hash = $h, last_modified_date = $now WHERE id = $b AND file_hash <> $h");
            command.P("$h", fileHash).P("$now", session.Now()).P("$b", bookId);
            var changed = command.ExecuteNonQuery() > 0;
            if (changed)
            {
                Writes.Log(session, ChangeKind.Book, bookId);
                // a file of a labelled series that was deleted for good is back: its labels (shelf picks) come back with it
                GoneSeriesSql.Restore(session, bookId, fileHash);
            }
            return changed;
        }, cancellationToken);
    }

    /// <summary>
    /// A new book whose file hash equals the hash of a book in the trash (a copy to another place that changed the file time, then the
    /// original deleted): when no other live book has that hash and the new book has no state of its own yet (no read progress, page bookmark, mark, read
    /// list, edited metadata, upload or replacement), the trashed book takes over the new file (path, library, series, name) and is
    /// restored, keeping its id, read progress, metadata, covers and lists; the new book row is removed. Labels follow as in a scan
    /// (an emptied series hands its labels on). Null when nothing was taken over, else the kept book and the thumbnail files of the
    /// removed row to delete.
    /// </summary>
    public Task<HashTakeOver?> TakeOverTrashedTwinAsync(string bookId, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync<HashTakeOver?>(session =>
        {
            var select = session.Command("""
                SELECT b.library_id, b.series_id, b.url, b.name, b.file_size, b.file_last_modified, b.oneshot, b.file_hash, b.file_title, b.file_number,
                       b.file_number_sort
                FROM book b
                WHERE b.id = $b AND b.deleted_date IS NULL AND b.file_hash <> '' AND b.uploaded_by IS NULL AND b.supersedes_book_id IS NULL
                  AND NOT EXISTS (SELECT 1 FROM book r WHERE r.supersedes_book_id = b.id)
                  AND NOT EXISTS (SELECT 1 FROM read_progress rp WHERE rp.book_id = b.id)
                  AND NOT EXISTS (SELECT 1 FROM page_bookmark pb WHERE pb.book_id = b.id AND pb.deleted = 0)
                  AND NOT EXISTS (SELECT 1 FROM reading_mark_book mb WHERE mb.book_id = b.id AND mb.set_date IS NOT NULL)
                  AND NOT EXISTS (SELECT 1 FROM readlist_book rb WHERE rb.book_id = b.id)
                  AND NOT EXISTS (SELECT 1 FROM book_metadata m WHERE m.book_id = b.id AND (m.title_lock OR m.summary_lock OR m.number_lock OR m.number_sort_lock
                      OR m.release_date_lock OR m.authors_lock OR m.tags_lock OR m.isbn_lock OR m.links_lock))
                """);
            select.P("$b", bookId);
            string libraryId, seriesId, url, name, hash;
            long size;
            string modified;
            bool oneshot;
            string? fileTitle, fileNumber;
            double? fileNumberSort;
            using (var reader = select.ExecuteReader())
            {
                if (!reader.Read())
                {
                    return null;
                }
                (libraryId, seriesId, url, name, size, modified, oneshot, hash) = (reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                    reader.GetInt64(4), reader.GetString(5), reader.Bool(6), reader.GetString(7));
                (fileTitle, fileNumber, fileNumberSort) = (reader.StrOrNull(8), reader.StrOrNull(9), reader.IsDBNull(10) ? null : reader.GetDouble(10));
            }
            var others = session.Command("SELECT COUNT(*) FROM book WHERE file_hash = $h AND deleted_date IS NULL AND id <> $b");
            others.P("$h", hash).P("$b", bookId);
            if ((long)others.ExecuteScalar()! > 0)
            {
                return null;
            }
            var twin = session.Command($"""
                SELECT id, series_id, name, file_title FROM book
                WHERE id IN ({KnownHashSql.BookIds("$h")}) AND deleted_date IS NOT NULL AND id <> $b
                ORDER BY deleted_date DESC LIMIT 1
                """);
            twin.P("$h", hash).P("$b", bookId);
            string twinId, twinSeries, twinName;
            string? twinTitle;
            using (var reader = twin.ExecuteReader())
            {
                if (!reader.Read())
                {
                    return null;
                }
                (twinId, twinSeries, twinName, twinTitle) = (reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.StrOrNull(3));
            }
            var now = session.Now();
            var files = new List<string>();
            var thumbnails = session.Command("SELECT file_name FROM thumbnail WHERE owner_kind = 'book' AND owner_id = $b");
            thumbnails.P("$b", bookId);
            using (var reader = thumbnails.ExecuteReader())
            {
                while (reader.Read())
                {
                    files.Add(reader.GetString(0));
                }
            }
            var delete = session.Command("DELETE FROM book WHERE id = $b");
            delete.P("$b", bookId);
            delete.ExecuteNonQuery();
            var update = session.Command("""
                UPDATE book SET library_id = $l, series_id = $s, url = $u, name = $n, file_size = $size, file_last_modified = $m, oneshot = $o, deleted_date = NULL,
                    file_title = $ft, file_number = $fn, file_number_sort = $fs, last_modified_date = $now
                WHERE id = $id
                """);
            update.P("$l", libraryId).P("$s", seriesId).P("$u", url).P("$n", name).P("$size", size).P("$m", modified).P("$o", oneshot).P("$ft", fileTitle)
                .P("$fn", fileNumber).P("$fs", fileNumberSort).P("$now", now).P("$id", twinId);
            update.ExecuteNonQuery();
            KnownHashSql.SetOfFile(session, twinId, hash);
            FollowFileTitle(session, twinId, [twinName, twinTitle], fileTitle ?? name, now);
            Writes.IndexBook(session, twinId);
            Writes.Log(session, ChangeKind.Book, twinId);
            InheritLabels(session, seriesId, [twinSeries], onlyMoved: false, now);
            foreach (var touched in new[] { seriesId, twinSeries }.Distinct(StringComparer.Ordinal))
            {
                SortBooks(session, touched);
                MetadataWrites.RefreshSeriesAggregates(session, touched);
            }
            SupersedeSql.RefreshOriginalsOf(session, [twinId]);
            return new HashTakeOver(twinId, files);
        }, cancellationToken);
    }

    /// <summary>
    /// Applies metadata read from the book file, field by field unless locked. An imported number/numberSort is kept on later
    /// renumbering. Refreshes the series aggregates unless <paramref name="refreshSeries"/> is false (a scan analyzing many books of
    /// a series refreshes them once afterwards with <see cref="RefreshSeriesAggregatesAsync"/>). false when the book does not exist.
    /// </summary>
    public Task<bool> ApplyBookMetadataAsync(string bookId, BookMetadataInput input, CancellationToken cancellationToken = default, bool refreshSeries = true)
    {
        return database.WriteAsync(session =>
        {
            var locks = session.Command("""
                SELECT title_lock, summary_lock, number_lock, number_sort_lock, release_date_lock, authors_lock, tags_lock, isbn_lock, links_lock,
                       reading_direction_lock, publisher_lock
                FROM book_metadata WHERE book_id = $b
                """);
            locks.P("$b", bookId);
            bool[] l;
            using (var reader = locks.ExecuteReader())
            {
                if (!reader.Read())
                {
                    return false;
                }
                l = [reader.Bool(0), reader.Bool(1), reader.Bool(2), reader.Bool(3), reader.Bool(4), reader.Bool(5), reader.Bool(6), reader.Bool(7), reader.Bool(8),
                    reader.Bool(9), reader.Bool(10)];
            }
            var now = session.Now();
            var title = !l[0] && !string.IsNullOrWhiteSpace(input.Title) ? input.Title.Trim() : null;
            var update = session.Command("""
                UPDATE book_metadata SET
                    title = COALESCE($title, title), title_key = COALESCE($titleKey, title_key),
                    summary = COALESCE($summary, summary),
                    number = COALESCE($number, number),
                    number_sort = COALESCE($numberSort, number_sort),
                    number_source = CASE WHEN $number IS NOT NULL OR $numberSort IS NOT NULL THEN 1 ELSE number_source END,
                    release_date = CASE WHEN $hasRelease THEN $release ELSE release_date END,
                    isbn = COALESCE($isbn, isbn),
                    isbn_source = CASE WHEN $isbn IS NOT NULL THEN 'COMICINFO' ELSE isbn_source END,
                    reading_direction = COALESCE($direction, reading_direction),
                    publisher = COALESCE($publisher, publisher),
                    last_modified_date = $now
                WHERE book_id = $b
                """);
            update.P("$title", title).P("$titleKey", title is null ? null : TextKey.Fold(title))
                .P("$summary", l[1] ? null : input.Summary)
                .P("$number", l[2] || string.IsNullOrWhiteSpace(input.Number) ? null : input.Number.Trim())
                .P("$numberSort", l[3] ? null : input.NumberSort)
                .P("$hasRelease", !l[4] && input.ReleaseDate is not null).P("$release", input.ReleaseDate)
                .P("$isbn", l[7] ? null : input.Isbn)
                .P("$direction", l[9] || input.ReadingDirection is null ? null : EnumNames.Of(input.ReadingDirection.Value))
                .P("$publisher", l[10] || string.IsNullOrWhiteSpace(input.Publisher) ? null : input.Publisher.Trim())
                .P("$now", now).P("$b", bookId);
            update.ExecuteNonQuery();
            if (!l[5] && input.Authors is { } authors)
            {
                MetadataWrites.ReplaceBookAuthors(session, bookId, authors);
            }
            if (!l[6] && input.Tags is { } tags)
            {
                MetadataWrites.ReplaceBookTags(session, bookId, tags);
            }
            if (!l[8] && input.Links is { } links)
            {
                MetadataWrites.ReplaceBookLinks(session, bookId, links);
            }
            Touch(session, bookId, now);
            Writes.IndexBook(session, bookId);
            if (refreshSeries && Writes.SeriesOfBook(session, bookId) is { } seriesId)
            {
                MetadataWrites.RefreshSeriesAggregates(session, seriesId);
            }
            return true;
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<List<string>?> ApplyPdfMetadataAsync(string bookId, BookMetadataInput input, string? placeholderTitle, CancellationToken cancellationToken = default,
        bool refreshSeries = true)
    {
        return database.WriteAsync(session =>
        {
            var current = session.Command("""
                SELECT b.name, bm.title, bm.title_lock, bm.summary, bm.summary_lock, bm.authors_lock, bm.tags_lock
                FROM book b JOIN book_metadata bm ON bm.book_id = b.id
                WHERE b.id = $b
                """);
            current.P("$b", bookId);
            string name, title, summary;
            bool titleLock, summaryLock, authorsLock, tagsLock;
            using (var reader = current.ExecuteReader())
            {
                if (!reader.Read())
                {
                    return null;
                }
                name = reader.GetString(0);
                title = reader.GetString(1);
                titleLock = reader.Bool(2);
                summary = reader.GetString(3);
                summaryLock = reader.Bool(4);
                authorsLock = reader.Bool(5);
                tagsLock = reader.Bool(6);
            }
            var before = PdfMetadataSql.Get(session, bookId);
            var filled = new List<string>();

            // title: while it is the file name, or still the PDF's earlier title
            var titleFromPdf = before?.Title is { } pdfTitle && title == pdfTitle;
            var newTitle = !titleLock && input.Title?.Trim() is { Length: > 0 } t && t != title
                && (title == name || (placeholderTitle is not null && title == placeholderTitle) || titleFromPdf) ? t : null;
            var summaryFromPdf = before?.Summary is { } pdfSummary && summary == pdfSummary;
            var newSummary = !summaryLock && input.Summary?.Trim() is { Length: > 0 } s && s != summary && (summary.Length == 0 || summaryFromPdf) ? s : null;
            if (newTitle is not null || newSummary is not null)
            {
                var update = session.Command("""
                    UPDATE book_metadata SET title = COALESCE($title, title), title_key = COALESCE($titleKey, title_key), summary = COALESCE($summary, summary),
                        last_modified_date = $now
                    WHERE book_id = $b
                    """);
                update.P("$title", newTitle).P("$titleKey", newTitle is null ? null : TextKey.Fold(newTitle)).P("$summary", newSummary)
                    .P("$now", session.Now()).P("$b", bookId);
                update.ExecuteNonQuery();
                if (newTitle is not null) filled.Add("title");
                if (newSummary is not null) filled.Add("summary");
            }

            // writers: while the book has no authors, or still exactly the PDF's earlier ones
            var authorsKey = PdfMetadataSql.AuthorsKey(session, bookId);
            var authorsFromPdf = before?.Authors is { } pdfAuthors && authorsKey == PdfMetadataSql.Key(pdfAuthors.Split('\n'), sort: false);
            string? newAuthors = null;
            if (!authorsLock && input.Authors is { Count: > 0 } authors && (authorsKey.Length == 0 || authorsFromPdf)
                && PdfMetadataSql.Key(authors.Select(a => a.Name), sort: false) != authorsKey)
            {
                MetadataWrites.ReplaceBookAuthors(session, bookId, authors);
                newAuthors = PdfMetadataSql.Lines(authors.Select(a => a.Name));
                filled.Add("authors");
            }
            var tagsKey = PdfMetadataSql.TagsKey(session, bookId);
            var tagsFromPdf = before?.Tags is { } pdfTags && tagsKey == PdfMetadataSql.Key(pdfTags.Split('\n'), sort: true);
            string? newTags = null;
            if (!tagsLock && input.Tags is { Count: > 0 } tags && (tagsKey.Length == 0 || tagsFromPdf) && PdfMetadataSql.Key(tags, sort: true) != tagsKey)
            {
                MetadataWrites.ReplaceBookTags(session, bookId, tags);
                newTags = PdfMetadataSql.Lines(tags);
                filled.Add("tags");
            }

            // remember what holds the PDF's values now; a field changed since by anything else is forgotten
            PdfMetadataSql.Set(session, bookId, new PdfMetadataSql.Filled(
                newTitle ?? (titleFromPdf ? before!.Title : null),
                newSummary ?? (summaryFromPdf ? before!.Summary : null),
                newAuthors ?? (authorsFromPdf ? before!.Authors : null),
                newTags ?? (tagsFromPdf ? before!.Tags : null)));
            if (filled.Count > 0)
            {
                var now = session.Now();
                Touch(session, bookId, now);
                Writes.IndexBook(session, bookId);
                if (refreshSeries && Writes.SeriesOfBook(session, bookId) is { } seriesId)
                {
                    MetadataWrites.RefreshSeriesAggregates(session, seriesId);
                }
            }
            return filled;
        }, cancellationToken);
    }

    /// <summary>Applies series metadata read from files, field by field unless locked; false when the series does not exist</summary>
    public Task<bool> ApplySeriesMetadataAsync(string seriesId, SeriesMetadataInput input, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var locks = session.Command("""
                SELECT status_lock, title_lock, title_sort_lock, summary_lock, reading_direction_lock, publisher_lock, age_rating_lock, language_lock,
                       genres_lock, tags_lock, total_book_count_lock, sharing_labels_lock, links_lock, alternate_titles_lock
                FROM series_metadata WHERE series_id = $s
                """);
            locks.P("$s", seriesId);
            bool[] l;
            using (var reader = locks.ExecuteReader())
            {
                if (!reader.Read())
                {
                    return false;
                }
                l = new bool[14];
                for (var i = 0; i < l.Length; i++)
                {
                    l[i] = reader.Bool(i);
                }
            }
            var now = session.Now();
            var title = !l[1] && !string.IsNullOrWhiteSpace(input.Title) ? input.Title.Trim() : null;
            var titleSort = !l[2] && !string.IsNullOrWhiteSpace(input.TitleSort) ? input.TitleSort.Trim() : null;
            var update = session.Command("""
                UPDATE series_metadata SET
                    status = COALESCE($status, status),
                    title = COALESCE($title, title), title_key = COALESCE($titleKey, title_key),
                    title_sort = COALESCE($titleSort, title_sort), title_sort_key = COALESCE($titleSortKey, title_sort_key),
                    summary = COALESCE($summary, summary),
                    reading_direction = COALESCE($direction, reading_direction),
                    publisher = COALESCE($publisher, publisher),
                    age_rating = COALESCE($age, age_rating),
                    language = COALESCE($language, language),
                    total_book_count = COALESCE($total, total_book_count),
                    last_modified_date = $now
                WHERE series_id = $s
                """);
            update.P("$status", l[0] || input.Status is null ? null : EnumNames.Of(input.Status.Value))
                .P("$title", title).P("$titleKey", title is null ? null : TextKey.Fold(title))
                .P("$titleSort", titleSort).P("$titleSortKey", titleSort is null ? null : TextKey.Fold(titleSort))
                .P("$summary", l[3] ? null : input.Summary)
                .P("$direction", l[4] || input.ReadingDirection is null ? null : EnumNames.Of(input.ReadingDirection.Value))
                .P("$publisher", l[5] ? null : input.Publisher)
                .P("$age", l[6] ? null : input.AgeRating)
                .P("$language", l[7] ? null : input.Language)
                .P("$total", l[10] ? null : input.TotalBookCount)
                .P("$now", now).P("$s", seriesId);
            update.ExecuteNonQuery();
            if (!l[8] && input.Genres is { } genres) MetadataWrites.ReplaceSeriesSet(session, seriesId, MetadataWrites.SeriesSet.Genres, genres);
            if (!l[9] && input.Tags is { } tags) MetadataWrites.ReplaceSeriesSet(session, seriesId, MetadataWrites.SeriesSet.Tags, tags);
            if (!l[11] && input.SharingLabels is { } labels) MetadataWrites.ReplaceSeriesSet(session, seriesId, MetadataWrites.SeriesSet.SharingLabels, labels);
            if (!l[12] && input.Links is { } links) MetadataWrites.ReplaceSeriesLinks(session, seriesId, links);
            if (!l[13] && input.AlternateTitles is { } alternates) MetadataWrites.ReplaceAlternateTitles(session, seriesId, alternates);
            var touch = session.Command("UPDATE series SET last_modified_date = $now WHERE id = $s");
            touch.P("$now", now).P("$s", seriesId);
            touch.ExecuteNonQuery();
            Writes.IndexSeries(session, seriesId);
            Writes.Log(session, ChangeKind.Series, seriesId);
            if (title is not null)
            {
                // books embed seriesTitle
                Writes.LogBooksOfSeries(session, seriesId);
            }
            return true;
        }, cancellationToken);
    }

    /// <summary>Renumbers the books of a series and refreshes its aggregates (normally done by <see cref="ScanSeriesAsync"/>)</summary>
    public Task SortBooksAsync(string seriesId, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            SortBooks(session, seriesId);
            MetadataWrites.RefreshSeriesAggregates(session, seriesId);
        }, cancellationToken);
    }

    /// <summary>Recomputes booksCount, the books metadata aggregation and the read counters of a series</summary>
    public Task RefreshSeriesAggregatesAsync(string seriesId, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session => MetadataWrites.RefreshSeriesAggregates(session, seriesId), cancellationToken);
    }

    private static (string Id, bool Created, bool Changed) UpsertSeries(DbSession session, string libraryId, ScannedSeries series, DateTime now)
    {
        var find = session.Command("SELECT id, name, file_last_modified, deleted_date, oneshot, file_title, folder, folder_author FROM series WHERE library_id = $l AND url = $u");
        find.P("$l", libraryId).P("$u", series.Url);
        string? id = null;
        var same = false;
        string? oldName = null;
        string? oldTitle = null;
        string? oldAuthor = null;
        using (var reader = find.ExecuteReader())
        {
            if (reader.Read())
            {
                id = reader.GetString(0);
                oldName = reader.GetString(1);
                oldTitle = reader.StrOrNull(5);
                oldAuthor = reader.StrOrNull(7);
                same = oldName == series.Name && reader.GetString(2) == Db.Ts(series.FileLastModified) && reader.IsDBNull(3) && reader.Bool(4) == series.Oneshot
                    && oldTitle == series.Title && reader.GetString(6) == series.Folder && oldAuthor == series.FolderAuthor;
            }
        }
        if (id is not null)
        {
            if (!same)
            {
                var update = session.Command("""
                    UPDATE series SET name = $n, file_last_modified = $m, oneshot = $o, file_title = $ft, folder = $folder, folder_author = $author,
                        deleted_date = NULL, last_modified_date = $now WHERE id = $id
                    """);
                update.P("$n", series.Name).P("$m", series.FileLastModified).P("$o", series.Oneshot).P("$ft", series.Title).P("$folder", series.Folder).P("$author", series.FolderAuthor)
                    .P("$now", now).P("$id", id);
                update.ExecuteNonQuery();
                FollowFileTitle(session, id, [oldName, oldTitle], series.Title ?? series.Name);
                if (oldAuthor != series.FolderAuthor)
                {
                    IndexBooksOf(session, id);
                }
                Writes.Log(session, ChangeKind.Series, id);
            }
            return (id, false, !same);
        }

        id = Tsid.New();
        var insert = session.Command("""
            INSERT INTO series (id, library_id, name, url, file_last_modified, book_count, oneshot, file_title, folder, folder_author, created_date, last_modified_date)
            VALUES ($id, $l, $n, $u, $m, 0, $o, $ft, $folder, $author, $now, $now)
            """);
        insert.P("$id", id).P("$l", libraryId).P("$n", series.Name).P("$u", series.Url).P("$m", series.FileLastModified).P("$o", series.Oneshot)
            .P("$ft", series.Title).P("$folder", series.Folder).P("$author", series.FolderAuthor).P("$now", now);
        insert.ExecuteNonQuery();
        var metadata = session.Command("""
            INSERT INTO series_metadata (series_id, title, title_key, title_sort, title_sort_key, books_created_date, books_last_modified_date, created_date, last_modified_date)
            VALUES ($id, $t, $k, $t, $k, $now, $now, $now, $now)
            """);
        var title = series.Title ?? series.Name;
        metadata.P("$id", id).P("$t", title).P("$k", TextKey.Fold(title)).P("$now", now);
        metadata.ExecuteNonQuery();
        Writes.IndexSeries(session, id);
        Writes.Log(session, ChangeKind.Series, id);
        return (id, true, true);
    }

    /// <summary>The books of a series have another writer now (<see cref="BookCreditSql"/>): found by it, and sent to the apps again</summary>
    private static void IndexBooksOf(DbSession session, string seriesId)
    {
        var command = session.Command("SELECT id FROM book WHERE series_id = $s");
        command.P("$s", seriesId);
        var books = new List<string>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                books.Add(reader.GetString(0));
            }
        }
        foreach (var book in books)
        {
            Writes.IndexBook(session, book);
            Writes.Log(session, ChangeKind.Book, book);
        }
    }

    /// <summary>What a book's file name said at the last scan (book.file_title, file_number, file_number_sort)</summary>
    private sealed record FileNaming(string? Title, string? Number, float? NumberSort);

    private static FileNaming? FileNamingOf(DbSession session, string bookId)
    {
        var command = session.Command("SELECT file_title, file_number, file_number_sort FROM book WHERE id = $id");
        command.P("$id", bookId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? new FileNaming(reader.StrOrNull(0), reader.StrOrNull(1), reader.IsDBNull(2) ? null : (float)reader.GetDouble(2)) : null;
    }

    /// <summary>
    /// A renamed file (or new naming rules): the book's metadata title follows the new name while it is unlocked and still one the
    /// scanner set (the old file name or the title read from it); a title from ComicInfo or typed by a user stays.
    /// </summary>
    private static void FollowFileTitle(DbSession session, string bookId, string?[] scannerTitles, string title, DateTime now)
    {
        var command = session.Command("""
            UPDATE book_metadata SET title = $t, title_key = $k, last_modified_date = $now
            WHERE book_id = $id AND title_lock = 0 AND title <> $t AND (title = $a OR title = $b)
            """);
        command.P("$t", title).P("$k", TextKey.Fold(title)).P("$now", now).P("$id", bookId).P("$a", scannerTitles[0]).P("$b", scannerTitles[1]);
        if (command.ExecuteNonQuery() > 0)
        {
            Writes.IndexBook(session, bookId);
        }
    }

    /// <summary>The series' title and sort title follow its folder like a book's title follows its file (see the book's overload)</summary>
    private static void FollowFileTitle(DbSession session, string seriesId, string?[] scannerTitles, string title)
    {
        var command = session.Command("""
            UPDATE series_metadata SET
                title = CASE WHEN title_lock = 0 AND (title = $a OR title = $b) THEN $t ELSE title END,
                title_key = CASE WHEN title_lock = 0 AND (title = $a OR title = $b) THEN $k ELSE title_key END,
                title_sort = CASE WHEN title_sort_lock = 0 AND (title_sort = $a OR title_sort = $b) THEN $t ELSE title_sort END,
                title_sort_key = CASE WHEN title_sort_lock = 0 AND (title_sort = $a OR title_sort = $b) THEN $k ELSE title_sort_key END
            WHERE series_id = $id AND ((title_lock = 0 AND title <> $t AND (title = $a OR title = $b))
                OR (title_sort_lock = 0 AND title_sort <> $t AND (title_sort = $a OR title_sort = $b)))
            """);
        command.P("$t", title).P("$k", TextKey.Fold(title)).P("$id", seriesId).P("$a", scannerTitles[0]).P("$b", scannerTitles[1]);
        if (command.ExecuteNonQuery() > 0)
        {
            Writes.IndexSeries(session, seriesId);
            Writes.LogBooksOfSeries(session, seriesId);
        }
    }

    private static string InsertBook(DbSession session, string libraryId, string seriesId, ScannedBook book, DateTime now)
    {
        var id = Tsid.New();
        var insert = session.Command("""
            INSERT INTO book (id, book_key, series_id, library_id, name, url, number, file_size, file_last_modified, oneshot, file_title, file_number, file_number_sort,
                created_date, last_modified_date)
            VALUES ($id, (SELECT COALESCE(MAX(book_key), 0) + 1 FROM book), $s, $l, $n, $u, 0, $size, $m, $o, $ft, $fn, $fs, $now, $now)
            """);
        insert.P("$id", id).P("$s", seriesId).P("$l", libraryId).P("$n", book.Name).P("$u", book.Url).P("$size", book.FileSize)
            .P("$m", book.FileLastModified).P("$o", book.Oneshot).P("$ft", book.Title).P("$fn", book.Number).P("$fs", book.NumberSort).P("$now", now);
        insert.ExecuteNonQuery();
        var metadata = session.Command("""
            INSERT INTO book_metadata (book_id, title, title_key, created_date, last_modified_date) VALUES ($id, $t, $k, $now, $now)
            """);
        var title = book.Title ?? book.Name;
        metadata.P("$id", id).P("$t", title).P("$k", TextKey.Fold(title)).P("$now", now);
        metadata.ExecuteNonQuery();
        var media = session.Command("INSERT INTO media (book_id, created_date, last_modified_date) VALUES ($id, $now, $now)");
        media.P("$id", id).P("$now", now);
        media.ExecuteNonQuery();
        Writes.IndexBook(session, id);
        Writes.Log(session, ChangeKind.Book, id);
        return id;
    }

    private static void SoftDeleteBooks(DbSession session, IEnumerable<string> bookIds, DateTime now)
    {
        var command = session.Command("UPDATE book SET deleted_date = $now, last_modified_date = $now WHERE id = $id AND deleted_date IS NULL");
        var deleted = new List<string>();
        foreach (var id in bookIds)
        {
            command.Parameters.Clear();
            command.P("$now", now).P("$id", id);
            if (command.ExecuteNonQuery() > 0)
            {
                Writes.Log(session, ChangeKind.Book, id);
                deleted.Add(id);
            }
        }
        // a deleted replacement brings its original back
        SupersedeSql.RefreshOriginalsOf(session, deleted);
    }

    private static void SoftDeleteSeries(DbSession session, IEnumerable<string> seriesIds, DateTime now)
    {
        var series = session.Command("UPDATE series SET deleted_date = $now, last_modified_date = $now WHERE id = $id AND deleted_date IS NULL");
        var books = session.Command("UPDATE book SET deleted_date = $now, last_modified_date = $now WHERE series_id = $id AND deleted_date IS NULL RETURNING id");
        foreach (var id in seriesIds)
        {
            series.Parameters.Clear();
            series.P("$now", now).P("$id", id);
            if (series.ExecuteNonQuery() == 0)
            {
                continue;
            }
            Writes.Log(session, ChangeKind.Series, id);
            books.Parameters.Clear();
            books.P("$now", now).P("$id", id);
            var bookIds = new List<string>();
            using (var reader = books.ExecuteReader())
            {
                while (reader.Read())
                {
                    bookIds.Add(reader.GetString(0));
                }
            }
            foreach (var bookId in bookIds)
            {
                Writes.Log(session, ChangeKind.Book, bookId);
            }
            SupersedeSql.RefreshOriginalsOf(session, bookIds);
        }
    }

    /// <summary>
    /// Komga's sortBooks, ordered by number: non-deleted books get number = position (1-based) in the order of their numbers (from
    /// ComicInfo, else from the file name) when every book has one, else in natural order of their names (Komga's order, so a book
    /// with a number does not jump ahead of the books without). Metadata number and numberSort follow the number in the file name,
    /// else the position (kept above the numbers before it), unless locked or imported from ComicInfo.
    /// </summary>
    internal static void SortBooks(DbSession session, string seriesId)
    {
        // A book superseded by a replacement in the same series leaves the numbering, and the replacement sorts by the name of
        // the book it replaced: it takes the original's position and the books after it keep theirs. An original in another
        // series (a read-only library) keeps its place there.
        var select = session.Command("""
            SELECT b.id, COALESCE(o.name, b.name), b.number, bm.number, bm.number_sort, bm.number_lock, bm.number_sort_lock, bm.number_source,
                CASE WHEN o.id IS NULL THEN b.file_number ELSE o.file_number END, CASE WHEN o.id IS NULL THEN b.file_number_sort ELSE o.file_number_sort END
            FROM book b JOIN book_metadata bm ON bm.book_id = b.id
                LEFT JOIN book o ON o.id = b.supersedes_book_id AND o.series_id = b.series_id
            WHERE b.series_id = $s AND b.deleted_date IS NULL
              AND NOT EXISTS (SELECT 1 FROM book sup WHERE sup.supersedes_book_id = b.id AND sup.series_id = b.series_id AND sup.deleted_date IS NULL)
            """);
        select.P("$s", seriesId);
        var rows = new List<(string Id, string Key, int Number, string MetaNumber, double NumberSort, bool NumberLock, bool SortLock, bool Imported,
            string? FileNumber, double? FileSort, double? Order)>();
        using (var reader = select.ExecuteReader())
        {
            while (reader.Read())
            {
                var imported = reader.Bool(7);
                double? fileSort = reader.IsDBNull(9) ? null : reader.GetDouble(9);
                // ComicInfo's number wins over the file name's
                var order = imported || reader.Bool(6) ? reader.GetDouble(4) : fileSort;
                rows.Add((reader.GetString(0), NaturalComparer.Normalize(reader.GetString(1)), reader.GetInt32(2), reader.GetString(3), reader.GetDouble(4),
                    reader.Bool(5), reader.Bool(6), imported, reader.StrOrNull(8), fileSort, order));
            }
        }
        var byNumber = rows.All(row => row.Order is not null);
        rows.Sort((a, b) =>
        {
            var c = byNumber ? a.Order!.Value.CompareTo(b.Order!.Value) : 0;
            if (c == 0)
            {
                c = NaturalComparer.Instance.Compare(a.Key, b.Key);
            }
            return c != 0 ? c : string.CompareOrdinal(a.Id, b.Id);
        });
        var now = session.Now();
        var updateBook = session.Command("UPDATE book SET number = $n, last_modified_date = $now WHERE id = $id");
        var updateMeta = session.Command("UPDATE book_metadata SET number = $num, number_sort = $sort, last_modified_date = $now WHERE book_id = $id");
        var previousSort = double.NegativeInfinity;
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var position = i + 1;
            // a book without a number in its file name sorts after the numbered ones before it
            var fallback = Math.Max(position, Math.Floor(previousSort) + 1);
            var changed = false;
            if (row.Number != position)
            {
                updateBook.Parameters.Clear();
                updateBook.P("$n", position).P("$now", now).P("$id", row.Id);
                updateBook.ExecuteNonQuery();
                changed = true;
            }
            if (!row.Imported)
            {
                var number = row.NumberLock ? row.MetaNumber
                    : row.FileNumber ?? fallback.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var sort = row.SortLock ? row.NumberSort : row.FileSort ?? fallback;
                if (number != row.MetaNumber || Math.Abs(sort - row.NumberSort) > 0.0001)
                {
                    updateMeta.Parameters.Clear();
                    updateMeta.P("$num", number).P("$sort", sort).P("$now", now).P("$id", row.Id);
                    updateMeta.ExecuteNonQuery();
                    changed = true;
                }
            }
            if (changed)
            {
                Writes.Log(session, ChangeKind.Book, row.Id);
            }
            previousSort = row.Imported || row.SortLock ? row.NumberSort : row.FileSort ?? fallback;
        }
    }

    private static void Touch(DbSession session, string bookId, DateTime now)
    {
        var command = session.Command("UPDATE book SET last_modified_date = $now WHERE id = $b");
        command.P("$now", now).P("$b", bookId);
        command.ExecuteNonQuery();
        Writes.Log(session, ChangeKind.Book, bookId);
    }
}
