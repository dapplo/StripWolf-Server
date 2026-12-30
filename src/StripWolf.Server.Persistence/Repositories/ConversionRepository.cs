using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// The book-side records of library conversions (<c>convertToCbz</c>): the CBZ stored in the library's write folder for a
/// PDF/EPUB/solid archive and the state of the book's file it was made from (<c>book.converted_file</c>, <c>converted_source_stamp</c>).
/// The CBZ belongs to the book (same id, read progress, metadata): it is never a book of its own. The repository never touches files.
/// </summary>
public sealed class ConversionRepository(Database database) : IConversionRepository
{
    private const string Stamp = "b.file_size || ':' || b.file_last_modified";

    /// <summary>
    /// READY PDFs, comic EPUBs and standalone ACBF documents (text PDFs with <c>$text</c>, solid archives with <c>$solid</c>, the other
    /// RAR, 7z and TAR archives with <c>$archives</c>) of library <c>$l</c>, not deleted,
    /// not ignored and not superseded by an upload (aliases b, md)
    /// </summary>
    private const string Convertible = """
        b.library_id = $l AND b.deleted_date IS NULL AND b.ignored_reason IS NULL AND md.status = 'READY'
          AND md.page_count > 0
          AND (md.media_type = 'application/epub+zip' AND md.content_kind = 'COMIC'
               OR md.media_type = 'application/pdf' AND (COALESCE(md.content_kind, 'UNKNOWN') <> 'TEXT' OR $text)
               OR md.solid = 1 AND $solid
               OR md.solid = 0 AND $archives AND (md.media_type LIKE 'application/x-rar-compressed%' OR md.media_type IN ('application/x-7z-compressed', 'application/x-tar'))
               OR md.media_type = 'application/x-acbf+xml')
          AND NOT EXISTS (SELECT 1 FROM book r WHERE r.supersedes_book_id = b.id AND r.deleted_date IS NULL)
        """;

    /// <summary>A CBZ made from the current file state of book b is recorded (the file itself is not checked)</summary>
    private const string HasLibraryCbz = $"(b.converted_file IS NOT NULL AND b.converted_source_stamp = {Stamp})";

    /// <summary>
    /// READY PDFs and comic EPUBs (and text PDFs with <paramref name="includeText"/>; text EPUBs never; solid RAR/7z archives with
    /// <paramref name="includeSolid"/>, the other RAR, 7z and TAR archives with <paramref name="includeArchives"/>) of a library, not deleted, without a live CBZ made from their current file state, and not
    /// superseded by an upload. Ordered by id.
    /// </summary>
    public Task<List<ConversionCandidate>> ListCandidatesAsync(string libraryId, bool includeText, bool includeSolid, bool includeArchives, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command($"""
                SELECT b.id, b.series_id, b.url, md.media_type, md.content_kind, {Stamp}, md.solid
                FROM book b JOIN media md ON md.book_id = b.id
                WHERE {Convertible} AND NOT {HasLibraryCbz}
                ORDER BY b.id
                """);
            command.P("$l", libraryId).P("$text", includeText).P("$solid", includeSolid).P("$archives", includeArchives);
            var list = new List<ConversionCandidate>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new ConversionCandidate(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.StrOrNull(4), reader.GetString(5), reader.Bool(6)));
            }
            return list;
        }, cancellationToken);
    }

    /// <summary>
    /// The books <see cref="ListCandidatesAsync"/> considers, converted or not (with whether a library conversion of their current
    /// file exists): what the admin's library list counts. One indexed pass over the library's books, no file is touched.
    /// </summary>
    public Task<List<ConvertibleBook>> ListConvertibleAsync(string libraryId, bool includeText, bool includeSolid, bool includeArchives, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command($"""
                SELECT b.id, b.file_size, b.file_last_modified, md.media_type, md.content_kind, md.solid, {HasLibraryCbz}
                FROM book b JOIN media md ON md.book_id = b.id
                WHERE {Convertible}
                """);
            command.P("$l", libraryId).P("$text", includeText).P("$solid", includeSolid).P("$archives", includeArchives);
            var list = new List<ConvertibleBook>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new ConvertibleBook(reader.GetString(0), reader.Long(1), reader.Time(2), reader.GetString(3), reader.StrOrNull(4), reader.Bool(5), reader.Bool(6)));
            }
            return list;
        }, cancellationToken);
    }

    /// <summary>The source file's current stamp (size:modification time), null when the book is gone or deleted</summary>
    public Task<string?> GetStampAsync(string bookId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command($"SELECT {Stamp} FROM book b WHERE b.id = $b AND b.deleted_date IS NULL");
            command.P("$b", bookId);
            return command.ScalarString();
        }, cancellationToken);
    }

    /// <summary>The CBZ recorded for a book (made from its current file or an earlier state), or null</summary>
    public Task<StoredConversion?> GetStoredAsync(string bookId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("SELECT converted_file, converted_source_stamp, converted_smaller FROM book WHERE id = $b AND converted_file IS NOT NULL");
            command.P("$b", bookId);
            using var reader = command.ExecuteReader();
            return reader.Read() ? new StoredConversion(reader.GetString(0), reader.StrOrNull(1), Smaller: reader.Bool(2)) : null;
        }, cancellationToken);
    }

    /// <summary>
    /// Records that the CBZ <paramref name="file"/> (in the library's write folder) was made from <paramref name="bookId"/> in the
    /// state <paramref name="stamp"/>; from now on the book's pages and its <c>?format=cbz</c> download come from it. False when the
    /// book is gone. A file belongs to one book: another book that still names it (its original is gone) forgets it.
    /// </summary>
    public Task<bool> RecordAsync(string bookId, string file, string stamp, long size, CancellationToken cancellationToken = default, bool smaller = false)
    {
        return database.WriteAsync(session =>
        {
            var update = session.Command("""
                UPDATE book SET converted_file = $f, converted_source_stamp = $stamp, converted_file_size = $size, converted_smaller = $smaller, converted_replaces = 0, last_modified_date = $now
                WHERE id = $b
                """);
            update.P("$f", file).P("$stamp", stamp).P("$size", size).P("$smaller", smaller).P("$now", session.Now()).P("$b", bookId);
            if (update.ExecuteNonQuery() == 0)
            {
                return false;
            }
            // through ix_book_converted_file: the + keeps SQLite from reading every book of the library instead
            var others = session.Command("""
                UPDATE book SET converted_file = NULL, converted_source_stamp = NULL, converted_file_size = NULL, converted_smaller = 0, converted_replaces = 0
                WHERE converted_file = $f AND id <> $b AND +library_id = (SELECT library_id FROM book WHERE id = $b)
                """);
            others.P("$f", file).P("$b", bookId);
            others.ExecuteNonQuery();
            Writes.Log(session, ChangeKind.Book, bookId);
            return true;
        }, cancellationToken);
    }

    /// <summary>
    /// The CBZs recorded for the books of a library whose file is there (not deleted), current or outdated; also of books
    /// whose original is gone when it takes its place with the next scan (<see cref="ListReplacingAsync"/>)
    /// </summary>
    public Task<List<StoredBookFile>> ListStoredAsync(string libraryId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("SELECT id, url, converted_file, converted_source_stamp, converted_smaller FROM book WHERE library_id = $l AND (deleted_date IS NULL OR converted_smaller = 1 OR converted_replaces = 1) AND converted_file IS NOT NULL ORDER BY id");
            command.P("$l", libraryId);
            using var reader = command.ExecuteReader();
            var files = new List<StoredBookFile>();
            while (reader.Read())
            {
                files.Add(new StoredBookFile(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.StrOrNull(3), reader.Bool(4)));
            }
            return files;
        }, cancellationToken);
    }

    public Task<List<string>> ListStoredFilesAsync(string libraryId, string folder, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            // a range of ix_book_converted_file: the + keeps SQLite from reading every book of the library instead
            var command = session.Command("""
                SELECT converted_file FROM book
                WHERE converted_file > $from AND converted_file < $to AND +library_id = $l AND (deleted_date IS NULL OR converted_smaller = 1 OR converted_replaces = 1)
                """);
            command.P("$l", libraryId).P("$from", folder + Path.DirectorySeparatorChar).P("$to", folder + (char)(Path.DirectorySeparatorChar + 1));
            using var reader = command.ExecuteReader();
            var files = new List<string>();
            while (reader.Read())
            {
                files.Add(reader.GetString(0));
            }
            return files;
        }, cancellationToken);
    }

    /// <summary>
    /// Marks the CBZ recorded for a book as outdated: a stamp no file state has (not NULL, which <see cref="HasLibraryCbz"/> would turn
    /// into NULL instead of false), so the book is converted again
    /// </summary>
    public Task<bool> MarkOutdatedAsync(string bookId, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var update = session.Command("UPDATE book SET converted_source_stamp = 'outdated' WHERE id = $b AND converted_file IS NOT NULL");
            update.P("$b", bookId);
            if (update.ExecuteNonQuery() == 0)
            {
                return false;
            }
            Writes.Log(session, ChangeKind.Book, bookId);
            return true;
        }, cancellationToken);
    }

    /// <summary>
    /// The stored CBZs of a library that take their original's place when it is gone (smaller copies, and those marked by
    /// <see cref="SetReplacesAsync"/>), also of books whose original is gone already, by book id
    /// </summary>
    public Task<List<ReplacingCopy>> ListReplacingAsync(string libraryId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command($"""
                SELECT b.id, b.url, b.converted_file, coalesce(b.converted_source_stamp = {Stamp}, 0), b.deleted_date, b.converted_smaller FROM book b
                WHERE b.library_id = $l AND (b.converted_smaller = 1 OR b.converted_replaces = 1) AND b.converted_file IS NOT NULL ORDER BY b.id
                """);
            command.P("$l", libraryId);
            using var reader = command.ExecuteReader();
            var copies = new List<ReplacingCopy>();
            while (reader.Read())
            {
                copies.Add(new ReplacingCopy(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.Bool(3), !reader.IsDBNull(4), reader.Bool(5)));
            }
            return copies;
        }, cancellationToken);
    }

    public Task SetReplacesAsync(string bookId, bool replaces, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var update = session.Command("UPDATE book SET converted_replaces = $r WHERE id = $b AND converted_file IS NOT NULL");
            update.P("$r", replaces).P("$b", bookId);
            update.ExecuteNonQuery();
        }, cancellationToken);
    }

    public Task<List<ReplaceableOriginal>> ListReplaceableAsync(string libraryId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command($"""
                SELECT b.id, b.url, b.file_size, b.converted_file_size, b.converted_smaller FROM book b JOIN media md ON md.book_id = b.id
                WHERE b.library_id = $l AND b.deleted_date IS NULL AND b.ignored_reason IS NULL AND md.status = 'READY' AND {HasLibraryCbz}
                  AND NOT EXISTS (SELECT 1 FROM book r WHERE r.supersedes_book_id = b.id AND r.deleted_date IS NULL)
                ORDER BY b.id
                """);
            command.P("$l", libraryId);
            using var reader = command.ExecuteReader();
            var list = new List<ReplaceableOriginal>();
            while (reader.Read())
            {
                list.Add(new ReplaceableOriginal(reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.IsDBNull(3) ? 0 : reader.GetInt64(3), reader.Bool(4)));
            }
            return list;
        }, cancellationToken);
    }

    /// <summary>Forgets the CBZ recorded for a book (its file was deleted)</summary>
    public Task ClearAsync(string bookId, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var update = session.Command("UPDATE book SET converted_file = NULL, converted_source_stamp = NULL, converted_file_size = NULL, converted_smaller = 0, converted_replaces = 0, last_modified_date = $now WHERE id = $b");
            update.P("$now", session.Now()).P("$b", bookId);
            if (update.ExecuteNonQuery() > 0)
            {
                Writes.Log(session, ChangeKind.Book, bookId);
            }
            return true;
        }, cancellationToken);
    }

    /// <summary>
    /// The books after <paramref name="after"/> (by id) with a recorded CBZ whose size is not known yet (stored before the size was
    /// recorded), at most <paramref name="limit"/>
    /// </summary>
    public Task<List<StoredConversion>> ListWithoutSizeAsync(string after, int limit, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT id, converted_file, converted_source_stamp FROM book
                WHERE id > $after AND converted_file IS NOT NULL AND converted_file_size IS NULL ORDER BY id LIMIT $limit
                """);
            command.P("$after", after).P("$limit", limit);
            using var reader = command.ExecuteReader();
            var list = new List<StoredConversion>();
            while (reader.Read())
            {
                list.Add(new StoredConversion(reader.GetString(1), reader.StrOrNull(2), reader.GetString(0)));
            }
            return list;
        }, cancellationToken);
    }

    /// <summary>Records the size of a book's CBZ, if it is still the recorded one</summary>
    public Task SetSizeAsync(string bookId, string file, long size, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var update = session.Command("UPDATE book SET converted_file_size = $size, last_modified_date = $now WHERE id = $b AND converted_file = $f");
            update.P("$size", size).P("$now", session.Now()).P("$b", bookId).P("$f", file);
            if (update.ExecuteNonQuery() > 0)
            {
                Writes.Log(session, ChangeKind.Book, bookId);
            }
            return true;
        }, cancellationToken);
    }
}
