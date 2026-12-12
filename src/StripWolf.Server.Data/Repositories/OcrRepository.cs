using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Data.Sql;

namespace StripWolf.Server.Data.Repositories;

/// <summary>Results of an OCR search of a book's imprint page (<c>book_ocr.result</c>)</summary>
public static class OcrResults
{
    /// <summary>A valid ISBN was read on a text page</summary>
    public const string Found = "FOUND";

    /// <summary>Text pages were read, none had an ISBN</summary>
    public const string None = "NONE";

    /// <summary>None of the pages looked at holds only text</summary>
    public const string NoTextPage = "NO_TEXT_PAGE";

    /// <summary>A page could not be read (not decodable, too large, the file is gone)</summary>
    public const string Failed = "FAILED";
}

/// <summary>One OCR search to store: what it found and where</summary>
public sealed record OcrScan(string Result, string? Isbn, int? Page, string? Line, int Pages, double Seconds);

/// <summary>The stored OCR search of a book</summary>
public sealed record OcrScanState(string Result, string? Isbn, int? Page, string? Line, int Pages, double Seconds, DateTime ScannedDate);

/// <summary>
/// State of the OCR search of imprint pages (library option <c>importOcrIsbn</c>, docs/ocr.md): which books still need it, and the
/// result of each search with the file state and the reader version it was made with. A book needs a search when it needs an ISBN
/// like for the barcode search (READY with pages, in the catalogue, no ISBN, none locked, no GTIN in ComicInfo.xml), its last page was
/// searched for a barcode already when the library reads barcodes (the barcode is cheaper and comes first), and it was never read by
/// OCR, its file changed since, or nothing was found by an older reader.
/// </summary>
public sealed class OcrRepository(Database database)
{
    /// <summary>The books that need a search (aliases b, md, bm, ci, l, bc, bo; the reader version is <paramref name="version"/>)</summary>
    internal static string Pending(string version) => $"""
        b.deleted_date IS NULL AND b.ignored_reason IS NULL AND md.status = 'READY' AND md.page_count > 0
        AND bm.isbn = '' AND bm.isbn_lock = 0 AND COALESCE(ci.gtin, '') = ''
        AND NOT EXISTS (SELECT 1 FROM book sup WHERE sup.supersedes_book_id = b.id AND sup.deleted_date IS NULL)
        AND (l.import_barcode_isbn = 0
             OR (bc.book_id IS NOT NULL AND bc.file_size = b.file_size AND bc.file_last_modified = b.file_last_modified))
        AND (bo.book_id IS NULL OR bo.file_size <> b.file_size OR bo.file_last_modified <> b.file_last_modified
             OR (bo.result <> '{OcrResults.Found}' AND bo.reader_version < {version}))
        """;

    private const string PendingFrom = """
        FROM book b
        JOIN library l ON l.id = b.library_id
        JOIN media md ON md.book_id = b.id
        JOIN book_metadata bm ON bm.book_id = b.id
        LEFT JOIN book_comicinfo ci ON ci.book_id = b.id
        LEFT JOIN book_barcode bc ON bc.book_id = b.id
        LEFT JOIN book_ocr bo ON bo.book_id = b.id
        """;

    /// <summary>The ids of the books of a library that need a search by reader <paramref name="readerVersion"/>, in id order (oldest first)</summary>
    public Task<List<string>> ListPendingAsync(string libraryId, int readerVersion, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command($"SELECT b.id {PendingFrom} WHERE b.library_id = $l AND {Pending("$v")} ORDER BY b.id");
            command.P("$l", libraryId).P("$v", readerVersion);
            var ids = new List<string>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                ids.Add(reader.GetString(0));
            }
            return ids;
        }, cancellationToken);
    }

    /// <summary>Books that need a search per library with the option on (libraries without such books are left out)</summary>
    public Task<Dictionary<string, int>> CountPendingAsync(int readerVersion, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command($"SELECT b.library_id, COUNT(*) {PendingFrom} WHERE l.import_ocr_isbn = 1 AND {Pending("$v")} GROUP BY b.library_id");
            command.P("$v", readerVersion);
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                counts[reader.GetString(0)] = reader.GetInt32(1);
            }
            return counts;
        }, cancellationToken);
    }

    /// <summary>The stored search of a book, null when it was never searched</summary>
    public Task<OcrScanState?> GetAsync(string bookId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("SELECT result, isbn, page, line, pages, seconds, scanned_date FROM book_ocr WHERE book_id = $b");
            command.P("$b", bookId);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new OcrScanState(reader.GetString(0), reader.StrOrNull(1), reader.IsDBNull(2) ? null : reader.GetInt32(2), reader.StrOrNull(3), reader.GetInt32(4),
                    reader.GetDouble(5), reader.Time(6))
                : null;
        }, cancellationToken);
    }

    /// <summary>
    /// Stores the result of a search of the file state <paramref name="fileSize"/>/<paramref name="fileLastModified"/> (nothing is
    /// stored when the file changed meanwhile: the book is read again). With an ISBN the book's ISBN is set with the source
    /// <c>OCR</c>, but only while it has none and it is not locked (an ISBN from the file, a barcode or a user always wins). True
    /// when the ISBN was set.
    /// </summary>
    public Task<bool> SaveAsync(string bookId, long fileSize, DateTime fileLastModified, int readerVersion, OcrScan scan,
        CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var now = session.Now();
            var save = session.Command("""
                INSERT INTO book_ocr (book_id, file_size, file_last_modified, reader_version, result, isbn, page, line, pages, seconds, scanned_date)
                SELECT id, file_size, file_last_modified, $v, $r, $isbn, $p, $line, $pages, $seconds, $now FROM book
                WHERE id = $b AND file_size = $size AND file_last_modified = $mod
                ON CONFLICT (book_id) DO UPDATE SET file_size = excluded.file_size, file_last_modified = excluded.file_last_modified,
                    reader_version = excluded.reader_version, result = excluded.result, isbn = excluded.isbn, page = excluded.page,
                    line = excluded.line, pages = excluded.pages, seconds = excluded.seconds, scanned_date = excluded.scanned_date
                """);
            save.P("$v", readerVersion).P("$r", scan.Result).P("$isbn", scan.Isbn).P("$p", scan.Page).P("$line", scan.Line).P("$pages", scan.Pages)
                .P("$seconds", Math.Round(scan.Seconds, 2)).P("$now", now).P("$b", bookId).P("$size", fileSize).P("$mod", fileLastModified);
            if (save.ExecuteNonQuery() == 0 || scan.Isbn is null)
            {
                return false;
            }
            var apply = session.Command($"""
                UPDATE book_metadata SET isbn = $isbn, isbn_source = '{IsbnSources.Ocr}', last_modified_date = $now
                WHERE book_id = $b AND isbn = '' AND isbn_lock = 0
                """);
            apply.P("$isbn", scan.Isbn).P("$now", now).P("$b", bookId);
            if (apply.ExecuteNonQuery() == 0)
            {
                return false;
            }
            var touch = session.Command("UPDATE book SET last_modified_date = $now WHERE id = $b");
            touch.P("$now", now).P("$b", bookId);
            touch.ExecuteNonQuery();
            Writes.Log(session, ChangeKind.Book, bookId);
            Writes.IndexBook(session, bookId);
            return true;
        }, cancellationToken);
    }
}
