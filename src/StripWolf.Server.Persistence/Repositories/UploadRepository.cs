using StripWolf.Server.Domain;
using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// Upload sessions and the book-side records of uploads: who uploaded a file, which original an upload supersedes (with its place,
/// edited metadata, read progress and read list memberships carried over) and hard deletion of uploaded files' books. The
/// repository never touches files.
/// </summary>
public sealed class UploadRepository(Database database) : IUploadRepository
{
    private const string SessionColumns = "id, user_id, library_id, series, file_name, size, xxh128, replaces_book_id, received, created_date, last_modified_date, placement";

    /// <summary>Creates a session unless the user or the server already has the maximum number of sessions (checked in the same transaction)</summary>
    public Task<(UploadCreateResult Result, UploadSessionRow? Row)> CreateAsync(string userId, string libraryId, string? series, string fileName, long size,
        string? xxh128, string? replacesBookId, string? placement, int maxPerUser, int maxTotal, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var count = session.Command("SELECT COUNT(*), COALESCE(SUM(user_id = $u), 0) FROM upload");
            count.P("$u", userId);
            long total, own;
            using (var reader = count.ExecuteReader())
            {
                reader.Read();
                total = reader.GetInt64(0);
                own = reader.GetInt64(1);
            }
            if (own >= maxPerUser)
            {
                return (UploadCreateResult.TooManyForUser, (UploadSessionRow?)null);
            }
            if (total >= maxTotal)
            {
                return (UploadCreateResult.TooManyInTotal, null);
            }
            var id = Tsid.New();
            var now = session.Now();
            var insert = session.Command("""
                INSERT INTO upload (id, user_id, library_id, series, file_name, size, xxh128, replaces_book_id, received, created_date, last_modified_date, placement)
                VALUES ($id, $u, $l, $s, $f, $size, $hash, $replaces, 0, $now, $now, $placement)
                """);
            insert.P("$id", id).P("$u", userId).P("$l", libraryId).P("$s", series).P("$f", fileName).P("$size", size).P("$hash", xxh128)
                .P("$replaces", replacesBookId).P("$now", now).P("$placement", placement);
            insert.ExecuteNonQuery();
            return (UploadCreateResult.Created, Get(session, id));
        }, cancellationToken);
    }

    /// <summary>A session, null when unknown</summary>
    public Task<UploadSessionRow?> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session => Get(session, id), cancellationToken);
    }

    /// <summary>Stores the number of bytes received (and touches the session); false when the session is gone</summary>
    public Task<bool> SetReceivedAsync(string id, long received, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var command = session.Command("UPDATE upload SET received = $r, last_modified_date = $now WHERE id = $id");
            command.P("$r", received).P("$now", session.Now()).P("$id", id);
            return command.ExecuteNonQuery() > 0;
        }, cancellationToken);
    }

    /// <summary>Deletes a session row; false when it did not exist</summary>
    public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var command = session.Command("DELETE FROM upload WHERE id = $id");
            command.P("$id", id);
            return command.ExecuteNonQuery() > 0;
        }, cancellationToken);
    }

    /// <summary>Deletes the sessions untouched since <paramref name="idleBefore"/>; returns their ids (the host deletes the temp files)</summary>
    public Task<List<string>> DeleteExpiredAsync(DateTime idleBefore, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var command = session.Command("DELETE FROM upload WHERE last_modified_date < $t RETURNING id");
            command.P("$t", idleBefore);
            var ids = new List<string>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                ids.Add(reader.GetString(0));
            }
            return ids;
        }, cancellationToken);
    }

    /// <summary>The ids of all sessions (to find orphaned temp files)</summary>
    public Task<HashSet<string>> ListIdsAsync(CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            using var reader = session.Command("SELECT id FROM upload").ExecuteReader();
            while (reader.Read())
            {
                ids.Add(reader.GetString(0));
            }
            return ids;
        }, cancellationToken);
    }

    /// <summary>The non-deleted, non-one-shot series folder names of a library (upload form autocomplete)</summary>
    public Task<List<string>> ListSeriesFoldersAsync(string libraryId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("SELECT name FROM series WHERE library_id = $l AND deleted_date IS NULL AND oneshot = 0 ORDER BY name COLLATE NOCASE LIMIT 5000");
            command.P("$l", libraryId);
            var list = new List<string>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(reader.GetString(0));
            }
            return list;
        }, cancellationToken);
    }

    /// <summary>The folder (url) of the library's series named <paramref name="name"/> (its folder name, case ignored), or null</summary>
    public Task<string?> FindSeriesUrlAsync(string libraryId, string name, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT url FROM series WHERE library_id = $l AND deleted_date IS NULL AND oneshot = 0 AND name = $n COLLATE NOCASE ORDER BY id LIMIT 1
                """);
            command.P("$l", libraryId).P("$n", name);
            return command.ScalarString();
        }, cancellationToken);
    }

    /// <summary>
    /// The file state of a book the caller can see (null otherwise). <see cref="BookFileState.Supersedes"/> and
    /// <see cref="BookFileState.SupersededBy"/> are only filled when the caller can see that other book.
    /// </summary>
    public Task<BookFileState?> GetFileStateAsync(string bookId, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var p = new SqlParams();
            var origin = AccessSql.Predicate(access, p, "o.library_id", "o.series_id", "om");
            var replacement = AccessSql.Predicate(access, p, "r.library_id", "r.series_id", "rm");
            using var command = session.NewCommand($"""
                SELECT b.id, b.series_id, b.library_id, l.writable OR l.write_path IS NOT NULL, b.url, b.uploaded_by, b.uploaded_date,
                    (SELECT o.id FROM book o JOIN series_metadata om ON om.series_id = o.series_id WHERE o.id = b.supersedes_book_id AND {origin}),
                    (SELECT r.id FROM book r JOIN series_metadata rm ON rm.series_id = r.series_id
                        WHERE r.supersedes_book_id = b.id AND r.deleted_date IS NULL AND {replacement} ORDER BY r.id LIMIT 1),
                    md.page_count, b.converted_file IS NOT NULL AND b.converted_source_stamp = b.file_size || ':' || b.file_last_modified, s.url
                FROM book b JOIN library l ON l.id = b.library_id JOIN series s ON s.id = b.series_id JOIN series_metadata sm ON sm.series_id = b.series_id JOIN media md ON md.book_id = b.id
                WHERE b.id = {p.Add(bookId)} AND {AccessSql.Books(access, p)}
                """);
            p.ApplyTo(command);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new BookFileState(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.Bool(3), reader.GetString(4), reader.StrOrNull(5),
                    reader.TimeOrNull(6), reader.StrOrNull(7), reader.StrOrNull(8), reader.Int(9), reader.Bool(10), reader.GetString(11))
                : null;
        }, cancellationToken);
    }

    /// <summary>The live (not deleted) replacement of a book, whoever can see it; null when there is none</summary>
    public Task<string?> FindLiveReplacementAsync(string originalId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("SELECT id FROM book WHERE supersedes_book_id = $o AND deleted_date IS NULL ORDER BY id LIMIT 1");
            command.P("$o", originalId);
            return command.ScalarString();
        }, cancellationToken);
    }

    /// <summary>
    /// Records an upload on its book: uploader and time; for a replacement also the link to the book it supersedes (hidden while the
    /// replacement lives) and everything that makes the replacement take the original's place (<see cref="CarryOver"/>).
    /// </summary>
    public Task RecordUploadAsync(string bookId, string userId, string? supersedesBookId, int pageCount, string? receivedHash = null, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var now = session.Now();
            var update = session.Command("""
                UPDATE book SET uploaded_by = $u, uploaded_date = $now, supersedes_book_id = COALESCE($o, supersedes_book_id), last_modified_date = $now
                WHERE id = $b AND ($o IS NULL OR id <> $o)
                """);
            update.P("$u", userId).P("$now", now).P("$o", supersedesBookId).P("$b", bookId);
            if (update.ExecuteNonQuery() == 0)
            {
                return;
            }
            Writes.Log(session, ChangeKind.Book, bookId);
            if (!string.IsNullOrEmpty(receivedHash))
            {
                session.Command("INSERT OR REPLACE INTO book_received_hash (book_id, file_hash) VALUES ($b, $h)").P("$b", bookId).P("$h", receivedHash).ExecuteNonQuery();
            }
            if (supersedesBookId is null)
            {
                return;
            }
            CarryOver(session, bookId, supersedesBookId, pageCount, now);
        }, cancellationToken);
    }

    public Task<bool> SupersedeAsync(string bookId, string originalId, int pageCount, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var now = session.Now();
            var update = session.Command("""
                UPDATE book SET supersedes_book_id = $o, last_modified_date = $now WHERE id = $b AND id <> $o AND deleted_date IS NULL
                """);
            update.P("$now", now).P("$o", originalId).P("$b", bookId);
            if (update.ExecuteNonQuery() == 0)
            {
                return false;
            }
            Writes.Log(session, ChangeKind.Book, bookId);
            CarryOver(session, bookId, originalId, pageCount, now);
            return true;
        }, cancellationToken);

    /// <summary>
    /// Makes the replacement <paramref name="bookId"/> take the place of <paramref name="originalId"/>, which it supersedes:
    /// <list type="bullet">
    /// <item>the number and sort number (locked, so neither renumbering nor the new file's ComicInfo moves the book);</item>
    /// <item>every metadata field a user edited on the original (locked fields: title, summary, release date, ISBN, authors, tags,
    /// links, publisher), with its lock;</item>
    /// <item>every user's read progress (the page clamped to <paramref name="pageCount"/>; when that is unknown, only a completed state);</item>
    /// <item>the original's read list memberships, at the same position.</item>
    /// </list>
    /// Then the series are renumbered and refreshed, and the original is logged as hidden.
    /// </summary>
    internal static void CarryOver(DbSession session, string bookId, string originalId, int pageCount, DateTime now)
    {
        var metadata = session.Command("""
            UPDATE book_metadata SET
                number = o.number, number_lock = 1, number_sort = o.number_sort, number_sort_lock = 1,
                title = CASE WHEN o.title_lock THEN o.title ELSE book_metadata.title END,
                title_key = CASE WHEN o.title_lock THEN o.title_key ELSE book_metadata.title_key END,
                title_lock = MAX(book_metadata.title_lock, o.title_lock),
                summary = CASE WHEN o.summary_lock THEN o.summary ELSE book_metadata.summary END,
                summary_lock = MAX(book_metadata.summary_lock, o.summary_lock),
                release_date = CASE WHEN o.release_date_lock THEN o.release_date ELSE book_metadata.release_date END,
                release_date_lock = MAX(book_metadata.release_date_lock, o.release_date_lock),
                isbn = CASE WHEN o.isbn_lock THEN o.isbn ELSE book_metadata.isbn END,
                isbn_source = CASE WHEN o.isbn_lock THEN o.isbn_source ELSE book_metadata.isbn_source END,
                isbn_lock = MAX(book_metadata.isbn_lock, o.isbn_lock),
                authors_lock = MAX(book_metadata.authors_lock, o.authors_lock),
                tags_lock = MAX(book_metadata.tags_lock, o.tags_lock),
                links_lock = MAX(book_metadata.links_lock, o.links_lock),
                publisher = CASE WHEN o.publisher_lock THEN o.publisher ELSE book_metadata.publisher END,
                publisher_lock = MAX(book_metadata.publisher_lock, o.publisher_lock),
                last_modified_date = $now
            FROM (SELECT * FROM book_metadata WHERE book_id = $o) AS o
            WHERE book_metadata.book_id = $b
            """);
        metadata.P("$now", now).P("$o", originalId).P("$b", bookId);
        metadata.ExecuteNonQuery();
        var locks = session.Command("SELECT authors_lock, tags_lock, links_lock FROM book_metadata WHERE book_id = $o");
        locks.P("$o", originalId);
        bool authors = false, tags = false, links = false;
        using (var reader = locks.ExecuteReader())
        {
            if (reader.Read())
            {
                (authors, tags, links) = (reader.Bool(0), reader.Bool(1), reader.Bool(2));
            }
        }
        if (authors)
        {
            CopyRows(session, "book_author", "position, name, role", bookId, originalId);
        }
        if (tags)
        {
            CopyRows(session, "book_tag", "tag", bookId, originalId);
        }
        if (links)
        {
            CopyRows(session, "book_link", "position, label, url", bookId, originalId);
        }
        Writes.IndexBook(session, bookId);

        var carry = session.Command("""
            INSERT INTO read_progress (user_id, book_id, page, completed, read_date, device_id, device_name, created_date, last_modified_date)
            SELECT o.user_id, $b, CASE WHEN $pages <= 0 THEN 1 WHEN o.completed = 1 THEN $pages ELSE MIN(MAX(o.page, 1), $pages) END,
                o.completed, o.read_date, o.device_id, o.device_name, $now, $now
            FROM read_progress o WHERE o.book_id = $o AND ($pages > 0 OR o.completed = 1)
            ON CONFLICT (user_id, book_id) DO NOTHING
            RETURNING user_id
            """);
        carry.P("$b", bookId).P("$pages", pageCount).P("$now", now).P("$o", originalId);
        var users = new List<string>();
        using (var reader = carry.ExecuteReader())
        {
            while (reader.Read())
            {
                users.Add(reader.GetString(0));
            }
        }

        PageBookmarkRepository.Carry(session, originalId, bookId, pageCount);
        ReadingMarkSql.CarryBook(session, originalId, bookId);

        var lists = session.Command("""
            INSERT INTO readlist_book (readlist_id, book_id, number)
            SELECT readlist_id, $b, number FROM readlist_book WHERE book_id = $o
            ON CONFLICT (readlist_id, book_id) DO NOTHING
            RETURNING readlist_id
            """);
        lists.P("$b", bookId).P("$o", originalId);
        var readLists = new List<string>();
        using (var reader = lists.ExecuteReader())
        {
            while (reader.Read())
            {
                readLists.Add(reader.GetString(0));
            }
        }
        var touch = session.Command("UPDATE readlist SET last_modified_date = $now WHERE id = $r");
        foreach (var readList in readLists)
        {
            touch.Parameters.Clear();
            touch.P("$now", now).P("$r", readList);
            touch.ExecuteNonQuery();
            Writes.Log(session, ChangeKind.ReadList, readList);
        }

        if (Writes.SeriesOfBook(session, bookId) is { } seriesId)
        {
            foreach (var user in users)
            {
                Writes.Log(session, ChangeKind.ReadProgress, bookId, user);
            }
            // the original leaves the numbering when it is in the same series (ScanRepository.SortBooks)
            ScanRepository.SortBooks(session, seriesId);
            MetadataWrites.RefreshSeriesAggregates(session, seriesId);
        }
        SupersedeSql.RefreshOriginalsOf(session, [bookId]);
    }

    /// <summary>Replaces the rows of a per-book table of <paramref name="bookId"/> by those of <paramref name="originalId"/> (table and columns are constants)</summary>
    private static void CopyRows(DbSession session, string table, string columns, string bookId, string originalId)
    {
        var delete = session.Command($"DELETE FROM {table} WHERE book_id = $b");
        delete.P("$b", bookId);
        delete.ExecuteNonQuery();
        var insert = session.Command($"INSERT INTO {table} (book_id, {columns}) SELECT $b, {columns} FROM {table} WHERE book_id = $o");
        insert.P("$b", bookId).P("$o", originalId);
        insert.ExecuteNonQuery();
    }

    /// <summary>
    /// Hard-deletes a book whose file was deleted (progress, list memberships and thumbnail rows go with it; sync lists the deletion).
    /// Its series goes too when no book is left, otherwise it is renumbered. An original it superseded is listed again; a book that
    /// superseded it (it was itself a hidden original) now supersedes that original instead, so a chain stays hidden.
    /// Returns the thumbnail file names to delete, or null when the book did not exist.
    /// </summary>
    public Task<List<string>?> DeleteBookAsync(string bookId, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var find = session.Command("SELECT series_id, supersedes_book_id FROM book WHERE id = $b");
            find.P("$b", bookId);
            string seriesId;
            string? original;
            using (var reader = find.ExecuteReader())
            {
                if (!reader.Read())
                {
                    return null;
                }
                seriesId = reader.GetString(0);
                original = reader.StrOrNull(1);
            }
            // A -> B -> C (C replaced B, which replaced A), B deleted: C now replaces A, which stays hidden
            var relink = session.Command("UPDATE book SET supersedes_book_id = $o WHERE supersedes_book_id = $b");
            relink.P("$o", original).P("$b", bookId);
            relink.ExecuteNonQuery();
            var files = LibraryRepository.ThumbnailFiles(session, "SELECT file_name FROM thumbnail WHERE owner_kind = 'book' AND owner_id = $id", bookId);
            // the series' last book: a labelled series leaves a "gone from disk" record (before the book's hash goes)
            var others = session.Command("SELECT COUNT(*) FROM book WHERE series_id = $s AND id <> $b");
            others.P("$s", seriesId).P("$b", bookId);
            if (others.ScalarLong() == 0)
            {
                GoneSeriesSql.Remember(session, "SELECT $p", seriesId);
            }
            var delete = session.Command("DELETE FROM book WHERE id = $b");
            delete.P("$b", bookId);
            delete.ExecuteNonQuery();

            var left = session.Command("SELECT COUNT(*) FROM book WHERE series_id = $s");
            left.P("$s", seriesId);
            if (left.ScalarLong() == 0)
            {
                files.AddRange(LibraryRepository.ThumbnailFiles(session, "SELECT file_name FROM thumbnail WHERE owner_kind = 'series' AND owner_id = $id", seriesId));
                var series = session.Command("DELETE FROM series WHERE id = $s");
                series.P("$s", seriesId);
                series.ExecuteNonQuery();
            }
            else
            {
                ScanRepository.SortBooks(session, seriesId);
                MetadataWrites.RefreshSeriesAggregates(session, seriesId);
            }

            if (original is not null && Writes.SeriesOfBook(session, original) is { } originalSeries)
            {
                Writes.Log(session, ChangeKind.Book, original);
                MetadataWrites.RefreshSeriesAggregates(session, originalSeries);
            }
            return files;
        }, cancellationToken);
    }

    private static UploadSessionRow? Get(DbSession session, string id)
    {
        var command = session.Command($"SELECT {SessionColumns} FROM upload WHERE id = $id");
        command.P("$id", id);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new UploadSessionRow(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.StrOrNull(3), reader.GetString(4), reader.GetInt64(5),
                reader.StrOrNull(6), reader.StrOrNull(7), reader.GetInt64(8), reader.Time(9), reader.Time(10), reader.StrOrNull(11))
            : null;
    }
}
