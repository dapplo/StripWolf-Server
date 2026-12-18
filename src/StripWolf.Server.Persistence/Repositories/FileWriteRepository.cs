using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>The server's own writes into book files (<c>book_file_write</c>, docs/comicinfo.md "Writing details into the files")</summary>
public sealed class FileWriteRepository(Database database) : IFileWriteRepository
{
    /// <summary>Books whose details (or their series' details) changed since the file was compared with them, or never were</summary>
    private const string DueFrom = """
        FROM book b
        JOIN media md ON md.book_id = b.id
        JOIN book_metadata bm ON bm.book_id = b.id
        JOIN series_metadata sm ON sm.series_id = b.series_id
        LEFT JOIN book_file_write w ON w.book_id = b.id
        WHERE b.library_id = $l AND b.deleted_date IS NULL AND md.status = 'READY'
          AND (w.details_checked_date IS NULL OR w.details_checked_date < bm.last_modified_date OR w.details_checked_date < sm.last_modified_date)
        """;

    public Task RecordWriteAsync(string bookId, string writtenHash, long fileSize, DateTime fileLastModified, bool detailsChecked,
        CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var now = session.Now();
            var update = session.Command("""
                UPDATE book SET file_size = $size, file_last_modified = $m, last_modified_date = $now WHERE id = $b
                """);
            update.P("$size", fileSize).P("$m", fileLastModified).P("$now", now).P("$b", bookId);
            if (update.ExecuteNonQuery() == 0)
            {
                return;
            }
            // the content hash is the book's hash before the server's first write; a book not hashed yet has none to keep (its hash,
            // once read, is the written file's)
            var write = session.Command("""
                INSERT INTO book_file_write (book_id, content_hash, written_hash, written_date, details_checked_date)
                SELECT id, file_hash, CASE WHEN file_hash = '' THEN '' ELSE $h END, $now, CASE WHEN $checked THEN $now END FROM book WHERE id = $b
                ON CONFLICT (book_id) DO UPDATE SET
                    content_hash = CASE WHEN content_hash = '' THEN excluded.content_hash ELSE content_hash END,
                    written_hash = CASE WHEN (CASE WHEN content_hash = '' THEN excluded.content_hash ELSE content_hash END) = '' THEN '' ELSE $h END,
                    written_date = excluded.written_date,
                    details_checked_date = CASE WHEN $checked THEN excluded.written_date ELSE details_checked_date END
                """);
            write.P("$b", bookId).P("$h", writtenHash).P("$now", now).P("$checked", detailsChecked);
            write.ExecuteNonQuery();
            Writes.Log(session, ChangeKind.Book, bookId);
        }, cancellationToken);
    }

    public Task MarkDetailsCheckedAsync(string bookId, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var command = session.Command("""
                INSERT INTO book_file_write (book_id, details_checked_date) SELECT id, $now FROM book WHERE id = $b
                ON CONFLICT (book_id) DO UPDATE SET details_checked_date = excluded.details_checked_date
                """);
            command.P("$b", bookId).P("$now", session.Now());
            command.ExecuteNonQuery();
        }, cancellationToken);
    }

    public Task<List<string>> ListDetailsDueAsync(string libraryId, string? seriesId, string afterId, int limit, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command($"SELECT b.id {DueFrom} AND ($s IS NULL OR b.series_id = $s) AND b.id > $after ORDER BY b.id LIMIT $limit");
            command.P("$l", libraryId).P("$s", seriesId).P("$after", afterId).P("$limit", Math.Max(1, limit));
            var ids = new List<string>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                ids.Add(reader.GetString(0));
            }
            return ids;
        }, cancellationToken);
    }

    public Task<int> CountDetailsDueAsync(string libraryId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command($"SELECT COUNT(*) {DueFrom}");
            command.P("$l", libraryId);
            return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }, cancellationToken);
    }

    public Task<DateTime?> WrittenDateAsync(string bookId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("SELECT written_date FROM book_file_write WHERE book_id = $b AND written_date IS NOT NULL");
            command.P("$b", bookId);
            return command.ScalarString() is { } value ? Db.ParseTs(value) : (DateTime?)null;
        }, cancellationToken);
    }
}
