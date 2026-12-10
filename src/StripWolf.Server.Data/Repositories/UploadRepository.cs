using StripWolf.Server.Data.Sql;

namespace StripWolf.Server.Data.Repositories;

/// <summary>A stored upload session (table <c>upload</c>); the bytes are in a temp file named after <see cref="Id"/></summary>
public sealed record UploadSessionRow(
    string Id,
    string UserId,
    string LibraryId,
    string? Series,
    string FileName,
    long Size,
    string? Xxh128,
    string? ReplacesBookId,
    long Received,
    DateTime Created,
    DateTime LastModified);

/// <summary>Outcome of <see cref="UploadRepository.CreateAsync"/></summary>
public enum UploadCreateResult
{
    Created,

    /// <summary>The user has the maximum number of open sessions</summary>
    TooManyForUser,

    /// <summary>The server has the maximum number of open sessions</summary>
    TooManyInTotal,
}

/// <summary>Where a book's file lives and how it relates to uploads (see <see cref="UploadRepository.GetFileStateAsync"/>)</summary>
public sealed record BookFileState(
    string BookId,
    string SeriesId,
    string LibraryId,
    bool Writable,
    string Url,
    string? UploadedBy,
    DateTime? UploadedDate,
    string? Supersedes,
    string? SupersededBy,
    int PageCount,
    bool Converted = false);

/// <summary>
/// Upload sessions and the book-side records of uploads: who uploaded a file, which read-only original an upload supersedes (with
/// read progress carried over) and hard deletion of uploaded files' books. The repository never touches files.
/// </summary>
public sealed class UploadRepository(Database database)
{
    private const string SessionColumns = "id, user_id, library_id, series, file_name, size, xxh128, replaces_book_id, received, created_date, last_modified_date";

    /// <summary>Creates a session unless the user or the server already has the maximum number of sessions (checked in the same transaction)</summary>
    public Task<(UploadCreateResult Result, UploadSessionRow? Row)> CreateAsync(string userId, string libraryId, string? series, string fileName, long size,
        string? xxh128, string? replacesBookId, int maxPerUser, int maxTotal, CancellationToken cancellationToken = default)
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
                INSERT INTO upload (id, user_id, library_id, series, file_name, size, xxh128, replaces_book_id, received, created_date, last_modified_date)
                VALUES ($id, $u, $l, $s, $f, $size, $hash, $replaces, 0, $now, $now)
                """);
            insert.P("$id", id).P("$u", userId).P("$l", libraryId).P("$s", series).P("$f", fileName).P("$size", size).P("$hash", xxh128)
                .P("$replaces", replacesBookId).P("$now", now);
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
                SELECT b.id, b.series_id, b.library_id, l.writable, b.url, b.uploaded_by, b.uploaded_date,
                    (SELECT o.id FROM book o JOIN series_metadata om ON om.series_id = o.series_id WHERE o.id = b.supersedes_book_id AND {origin}),
                    (SELECT r.id FROM book r JOIN series_metadata rm ON rm.series_id = r.series_id
                        WHERE r.supersedes_book_id = b.id AND r.deleted_date IS NULL AND {replacement} ORDER BY r.id LIMIT 1),
                    md.page_count, b.converted_from_book_id IS NOT NULL
                FROM book b JOIN library l ON l.id = b.library_id JOIN series_metadata sm ON sm.series_id = b.series_id JOIN media md ON md.book_id = b.id
                WHERE b.id = {p.Add(bookId)} AND {AccessSql.Books(access, p)}
                """);
            p.ApplyTo(command);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new BookFileState(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.Bool(3), reader.GetString(4), reader.StrOrNull(5),
                    reader.TimeOrNull(6), reader.StrOrNull(7), reader.StrOrNull(8), reader.Int(9), reader.Bool(10))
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
    /// Records an upload on its book: uploader and time; for a replacement of a read-only original also the link, and the read
    /// progress of every user carried over (page and state when <paramref name="pageCount"/> equals the original's page count,
    /// otherwise only a completed state). The original is then hidden (series counts, sync) while the replacement lives.
    /// </summary>
    public Task RecordUploadAsync(string bookId, string userId, string? supersedesBookId, int pageCount, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var now = session.Now();
            var update = session.Command("""
                UPDATE book SET uploaded_by = $u, uploaded_date = $now, supersedes_book_id = COALESCE($o, supersedes_book_id), last_modified_date = $now
                WHERE id = $b
                """);
            update.P("$u", userId).P("$now", now).P("$o", supersedesBookId).P("$b", bookId);
            if (update.ExecuteNonQuery() == 0)
            {
                return;
            }
            Writes.Log(session, ChangeKind.Book, bookId);
            if (supersedesBookId is null)
            {
                return;
            }
            CarryProgress(session, bookId, supersedesBookId, pageCount, now);
        }, cancellationToken);
    }

    /// <summary>
    /// The read progress of every user on <paramref name="originalId"/> copied to its replacement <paramref name="bookId"/> (page and
    /// state when the page counts match, else only "completed"), the series refreshed and the original logged as hidden
    /// </summary>
    internal static void CarryProgress(DbSession session, string bookId, string originalId, int pageCount, DateTime now)
    {
        var originalPages = session.Command("SELECT page_count FROM media WHERE book_id = $o");
        originalPages.P("$o", originalId);
        var same = pageCount > 0 && originalPages.ScalarLong() == pageCount;
        var carry = session.Command("""
            INSERT INTO read_progress (user_id, book_id, page, completed, read_date, device_id, device_name, created_date, last_modified_date)
            SELECT o.user_id, $b, CASE WHEN $same THEN o.page ELSE MAX($pages, 1) END, o.completed, o.read_date, o.device_id, o.device_name, $now, $now
            FROM read_progress o WHERE o.book_id = $o AND ($same OR o.completed = 1)
            ON CONFLICT (user_id, book_id) DO NOTHING
            RETURNING user_id
            """);
        carry.P("$b", bookId).P("$same", same).P("$pages", pageCount).P("$now", now).P("$o", originalId);
        var users = new List<string>();
        using (var reader = carry.ExecuteReader())
        {
            while (reader.Read())
            {
                users.Add(reader.GetString(0));
            }
        }
        if (Writes.SeriesOfBook(session, bookId) is { } seriesId)
        {
            foreach (var user in users)
            {
                Writes.Log(session, ChangeKind.ReadProgress, bookId, user);
            }
            MetadataWrites.RefreshSeriesAggregates(session, seriesId);
        }
        SupersedeSql.RefreshOriginalsOf(session, [bookId]);
    }

    /// <summary>Points a book at its new file (a replacement with another extension); false when the book is gone</summary>
    public Task<bool> MoveBookFileAsync(string bookId, string url, string name, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var command = session.Command("UPDATE book SET url = $u, name = $n, last_modified_date = $now WHERE id = $b");
            command.P("$u", url).P("$n", name).P("$now", session.Now()).P("$b", bookId);
            if (command.ExecuteNonQuery() == 0)
            {
                return false;
            }
            Writes.IndexBook(session, bookId);
            Writes.Log(session, ChangeKind.Book, bookId);
            return true;
        }, cancellationToken);
    }

    /// <summary>
    /// Hard-deletes a book whose file was deleted (progress, list memberships and thumbnail rows go with it; sync lists the deletion).
    /// Its series goes too when no book is left, otherwise it is renumbered. An original it superseded is listed again.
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
            var files = LibraryRepository.ThumbnailFiles(session, "SELECT file_name FROM thumbnail WHERE owner_kind = 'book' AND owner_id = $id", bookId);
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
                reader.StrOrNull(6), reader.StrOrNull(7), reader.GetInt64(8), reader.Time(9), reader.Time(10))
            : null;
    }
}
