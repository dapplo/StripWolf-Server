using StripWolf.Server.Data.Sql;

namespace StripWolf.Server.Data.Repositories;

/// <summary>A PDF, EPUB or solid archive of a library that has no current CBZ yet (see <see cref="ConversionRepository.ListCandidatesAsync"/>)</summary>
/// <param name="Stamp">The source file's state (size:modification time) the conversion is recorded with</param>
/// <param name="Solid">True for a solid RAR or 7z archive</param>
public sealed record ConversionCandidate(string BookId, string SeriesId, string Url, string MediaType, string? ContentKind, string Stamp, bool Solid = false);

/// <summary>A PDF, EPUB or solid archive of a library that the server converts (see <see cref="ConversionRepository.ListConvertibleAsync"/>)</summary>
/// <param name="LibraryCbz">A live CBZ made from its current file state exists (a library conversion)</param>
public sealed record ConvertibleBook(string BookId, long FileSize, DateTime FileLastModified, string MediaType, string? ContentKind, bool Solid, bool LibraryCbz);

/// <summary>The live CBZ a library conversion made from a book</summary>
public sealed record ConvertedBook(string BookId, string LibraryId, string Url, string? Stamp);

/// <summary>
/// The book-side records of library conversions (<c>convertToCbz</c>): which CBZ was made from which PDF/EPUB/solid archive and from which state of
/// its file (<c>book.converted_from_book_id</c>, <c>converted_source_stamp</c>). The CBZ supersedes its source exactly like an
/// uploaded replacement (<c>supersedes_book_id</c>). The repository never touches files.
/// </summary>
public sealed class ConversionRepository(Database database)
{
    private const string Stamp = "b.file_size || ':' || b.file_last_modified";

    /// <summary>
    /// READY PDFs, comic EPUBs and standalone ACBF documents (text PDFs with <c>$text</c>, solid archives with <c>$solid</c>) of library <c>$l</c>, not deleted,
    /// not ignored, not a CBZ made by a conversion and not superseded by an upload (aliases b, md)
    /// </summary>
    private const string Convertible = """
        b.library_id = $l AND b.deleted_date IS NULL AND b.ignored_reason IS NULL AND b.converted_from_book_id IS NULL AND md.status = 'READY'
          AND md.page_count > 0
          AND (md.media_type = 'application/epub+zip' AND md.content_kind = 'COMIC'
               OR md.media_type = 'application/pdf' AND (COALESCE(md.content_kind, 'UNKNOWN') <> 'TEXT' OR $text)
               OR md.solid = 1 AND $solid
               OR md.media_type = 'application/x-acbf+xml')
          AND NOT EXISTS (SELECT 1 FROM book r WHERE r.supersedes_book_id = b.id AND r.deleted_date IS NULL
                          AND (r.converted_from_book_id IS NULL OR r.converted_from_book_id <> b.id))
        """;

    /// <summary>A live CBZ made from the current file state of book b exists</summary>
    private const string HasLibraryCbz =
        $"EXISTS (SELECT 1 FROM book c WHERE c.converted_from_book_id = b.id AND c.deleted_date IS NULL AND c.converted_source_stamp = {Stamp})";

    /// <summary>
    /// READY PDFs and comic EPUBs (and text PDFs with <paramref name="includeText"/>; text EPUBs never; solid RAR/7z archives with
    /// <paramref name="includeSolid"/>) of a library, not deleted, without a live CBZ made from their current file state, and not
    /// superseded by an upload. Ordered by id.
    /// </summary>
    public Task<List<ConversionCandidate>> ListCandidatesAsync(string libraryId, bool includeText, bool includeSolid, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command($"""
                SELECT b.id, b.series_id, b.url, md.media_type, md.content_kind, {Stamp}, md.solid
                FROM book b JOIN media md ON md.book_id = b.id
                WHERE {Convertible} AND NOT {HasLibraryCbz}
                ORDER BY b.id
                """);
            command.P("$l", libraryId).P("$text", includeText).P("$solid", includeSolid);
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
    public Task<List<ConvertibleBook>> ListConvertibleAsync(string libraryId, bool includeText, bool includeSolid, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command($"""
                SELECT b.id, b.file_size, b.file_last_modified, md.media_type, md.content_kind, md.solid, {HasLibraryCbz}
                FROM book b JOIN media md ON md.book_id = b.id
                WHERE {Convertible}
                """);
            command.P("$l", libraryId).P("$text", includeText).P("$solid", includeSolid);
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

    /// <summary>The live (not deleted) CBZ made from a book, or null</summary>
    public Task<ConvertedBook?> FindConvertedAsync(string sourceBookId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT id, library_id, url, converted_source_stamp FROM book
                WHERE converted_from_book_id = $s AND deleted_date IS NULL ORDER BY id LIMIT 1
                """);
            command.P("$s", sourceBookId);
            using var reader = command.ExecuteReader();
            return reader.Read() ? new ConvertedBook(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.StrOrNull(3)) : null;
        }, cancellationToken);
    }

    /// <summary>
    /// Records that <paramref name="bookId"/> (a CBZ registered by a scan of its file) was converted from <paramref name="sourceBookId"/>
    /// in the state <paramref name="stamp"/>: the CBZ supersedes the source (hidden while the CBZ lives) and takes its place like an
    /// uploaded replacement (<see cref="UploadRepository.CarryOver"/>). False when the CBZ's book is gone.
    /// </summary>
    public Task<bool> RecordAsync(string bookId, string sourceBookId, string stamp, int pageCount, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var now = session.Now();
            var update = session.Command("""
                UPDATE book SET converted_from_book_id = $s, converted_source_stamp = $stamp, supersedes_book_id = $s, last_modified_date = $now
                WHERE id = $b AND id <> $s
                """);
            update.P("$s", sourceBookId).P("$stamp", stamp).P("$now", now).P("$b", bookId);
            if (update.ExecuteNonQuery() == 0)
            {
                return false;
            }
            Writes.Log(session, ChangeKind.Book, bookId);
            UploadRepository.CarryOver(session, bookId, sourceBookId, pageCount, now);
            return true;
        }, cancellationToken);
    }
}
