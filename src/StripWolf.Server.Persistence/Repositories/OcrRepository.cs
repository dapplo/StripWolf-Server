using System.Globalization;
using StripWolf.Helpers;
using StripWolf.Server.Application.Identification;
using StripWolf.Formats.Ocr;
using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// State of the OCR search of imprint pages (library option <c>importOcrIsbn</c>, docs/ocr.md): which books still need it, and the
/// result of each search with the file state and the reader version it was made with. A book needs a search when it needs an ISBN
/// like for the barcode search (READY with pages, in the catalogue, no ISBN or one picked from a catalogue search, none locked, no
/// GTIN in ComicInfo.xml), its last page was searched for a barcode already when the library reads barcodes (the barcode is cheaper
/// and comes first: by the current barcode reader, so a book waits for the retry when a better barcode reader came, like reader
/// version 2), it has no issue UPC (a US comic: the UPC is its number, it carries no ISBN, and the UPC lookup gives its details), and it
/// was never read by OCR, its file changed since, or nothing was found by an older reader (a UPC the OCR read itself counts as found).
/// </summary>
public sealed class OcrRepository(Database database) : IOcrRepository
{
    /// <summary>The books that need a search (aliases b, md, bm, ci, l, bc, bo; the reader versions are <paramref name="version"/> and <paramref name="barcodeVersion"/>)</summary>
    internal static string Pending(string version, string barcodeVersion) => $"""
        {BarcodeRepository.InCatalogue}
        AND (bm.isbn = '' OR bm.isbn_source = '{IsbnSources.Matched}') AND bm.isbn_lock = 0 AND COALESCE(ci.gtin, '') = ''
        AND (l.import_barcode_isbn = 0
             OR (bc.book_id IS NOT NULL AND bc.file_size = b.file_size AND bc.file_last_modified = b.file_last_modified
                 AND (bc.result = '{BarcodeResults.Found}' OR {BarcodeRepository.Current(barcodeVersion)})))
        AND (bo.book_id IS NULL OR bo.file_size <> b.file_size OR bo.file_last_modified <> b.file_last_modified
             OR (bo.result <> '{OcrResults.Found}' AND NOT {Current(version)} AND NOT {OcrUpc}))
        AND NOT {OtherCode}
        """;

    /// <summary>
    /// The stored search (alias bo, of the book b with its media md) is as good as one by reader <paramref name="version"/>: made by it,
    /// or, when <see cref="ImprintPages.CloseUpVersion"/> is the current one, by an earlier one that read the book the same way: the
    /// barcode search saw no barcode it could not read, and for the version before <see cref="ImprintPages.AddedPagesVersion"/> the
    /// book's last page is taken for its back cover as before (<see cref="BarcodeRepository.MayHaveAddedPages"/>)
    /// </summary>
    internal static string Current(string version) => $"""
        (bo.reader_version >= {version}
         OR ({version} = {ImprintPages.CloseUpVersion} AND bc.unread_page IS NULL
             AND (bo.reader_version = {ImprintPages.AddedPagesVersion}
                  OR (bo.reader_version = {ImprintPages.AddedPagesVersion - 1} AND NOT {BarcodeRepository.MayHaveAddedPages}))))
        """;

    /// <summary>
    /// The book is identified by a code from its barcode or ComicInfo.xml (a UPC, a magazine's press code with its issue add-on, a
    /// shop's EAN-13; Robin, 2026-12-19: "If there is a barcode, why should an imprint scan be done?"): the OCR skips it (aliases b)
    /// </summary>
    private static readonly string OtherCode = UpcSql.BookHasCode($"g.source <> '{IsbnSources.Ocr}'");

    /// <summary>The OCR read a UPC in the book (at its current file state, the GTIN goes when the file changes; alias b)</summary>
    private static readonly string OcrUpc = UpcSql.BookHasUpc($"g.source = '{IsbnSources.Ocr}'");

    /// <summary>
    /// A book of the catalogue whose imprint pages were searched already (aliases b, md, bm, ci, bo), like
    /// <see cref="BarcodeRepository.Searched"/>: by the current reader or with an ISBN found, at the file state it has now, and its
    /// ISBN does not come from the file or its barcode, nor its barcode code unless the OCR found its ISBN (those make the search moot,
    /// <see cref="Pending"/> skips them). A book whose UPC the OCR read stays searched like one with an ISBN found.
    /// </summary>
    internal static string Searched(string version) => $"""
        {BarcodeRepository.InCatalogue}
        AND bm.isbn_source NOT IN ('{IsbnSources.ComicInfo}', '{IsbnSources.Barcode}') AND COALESCE(ci.gtin, '') = ''
        AND (bm.isbn_source = '{IsbnSources.Ocr}' OR NOT {OtherCode})
        AND bo.book_id IS NOT NULL AND bo.file_size = b.file_size AND bo.file_last_modified = b.file_last_modified
        AND (bo.result = '{OcrResults.Found}' OR {Current(version)} OR {OcrUpc})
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

    /// <summary>
    /// The books of a library that need a search by reader <paramref name="readerVersion"/>, series by series (oldest first) and in the
    /// order of their series, each with whether a book of its series has a code already
    /// </summary>
    public Task<List<PendingBook>> ListPendingAsync(string libraryId, int readerVersion, int barcodeVersion, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            // the series with a code are worked out once for the library, not per waiting book
            var command = session.Command($"""
                WITH coded AS (
                    SELECT DISTINCT sb.series_id
                    FROM book sb
                    JOIN book_metadata sm ON sm.book_id = sb.id
                    WHERE sb.library_id = $l AND sb.deleted_date IS NULL
                      AND ((sm.isbn <> '' AND sm.isbn_source <> '{IsbnSources.Matched}')
                           OR EXISTS (SELECT 1 FROM book_gtin sg WHERE sg.book_id = sb.id)))
                SELECT b.id, b.series_id, b.series_id IN (SELECT series_id FROM coded)
                {PendingFrom}
                WHERE b.library_id = $l AND {Pending("$v", "$bv")}
                ORDER BY b.series_id, b.number, b.id
                """);
            command.P("$l", libraryId).P("$v", readerVersion).P("$bv", barcodeVersion);
            var books = new List<PendingBook>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                books.Add(new PendingBook(reader.GetString(0), reader.GetString(1), reader.GetBoolean(2)));
            }
            return books;
        }, cancellationToken);
    }

    /// <summary>Books that need a search per library with the option on (libraries without such books are left out)</summary>
    public Task<Dictionary<string, int>> CountPendingAsync(int readerVersion, int barcodeVersion, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command($"SELECT b.library_id, COUNT(*) {PendingFrom} WHERE l.import_ocr_isbn = 1 AND {Pending("$v", "$bv")} GROUP BY b.library_id");
            command.P("$v", readerVersion).P("$bv", barcodeVersion);
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                counts[reader.GetString(0)] = reader.GetInt32(1);
            }
            return counts;
        }, cancellationToken);
    }

    /// <summary>Where the OCR search of a library stands by reader <paramref name="readerVersion"/> (searched, found, still to search)</summary>
    public Task<IsbnSearchCounts> CountAsync(string libraryId, int readerVersion, int barcodeVersion, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command($"""
                SELECT COALESCE(SUM(CASE WHEN {Searched("$v")} THEN 1 ELSE 0 END), 0),
                       COALESCE(SUM(CASE WHEN {Searched("$v")} AND bm.isbn_source = '{IsbnSources.Ocr}' THEN 1 ELSE 0 END), 0),
                       COALESCE(SUM(CASE WHEN {Searched("$v")} AND bm.isbn = '' AND EXISTS (SELECT 1 FROM book_gtin g WHERE g.book_id = b.id AND g.source = '{IsbnSources.Ocr}' AND {UpcSql.IsUpc}) THEN 1 ELSE 0 END), 0),
                       COALESCE(SUM(CASE WHEN {Pending("$v", "$bv")} THEN 1 ELSE 0 END), 0)
                {PendingFrom} WHERE b.library_id = $l AND b.deleted_date IS NULL
                """);
            command.P("$l", libraryId).P("$v", readerVersion).P("$bv", barcodeVersion);
            using var reader = command.ExecuteReader();
            reader.Read();
            return new IsbnSearchCounts(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(3), reader.GetInt32(2));
        }, cancellationToken);
    }

    public Task<List<OcrTimes>> TimesAsync(string libraryId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT o.result, COUNT(*), COALESCE(SUM(o.pages), 0), COALESCE(SUM(o.seconds), 0), COUNT(o.code)
                FROM book_ocr o
                JOIN book b ON b.id = o.book_id
                WHERE b.library_id = $l AND b.deleted_date IS NULL
                GROUP BY o.result
                ORDER BY o.result
                """);
            command.P("$l", libraryId);
            using var reader = command.ExecuteReader();
            var times = new List<OcrTimes>();
            while (reader.Read())
            {
                times.Add(new OcrTimes(reader.GetString(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetDouble(3), reader.GetInt32(4)));
            }
            return times;
        }, cancellationToken);
    }

    public Task<List<(int Page, int PageCount, int Count)>> FoundPagesAsync(string libraryId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT o.page, md.page_count, COUNT(*)
                FROM book_ocr o
                JOIN book b ON b.id = o.book_id
                JOIN media md ON md.book_id = o.book_id
                WHERE b.library_id = $l AND b.deleted_date IS NULL AND o.result = $found AND o.page IS NOT NULL AND md.page_count > 0
                GROUP BY o.page, md.page_count
                """);
            command.P("$l", libraryId).P("$found", OcrResults.Found);
            using var reader = command.ExecuteReader();
            var found = new List<(int Page, int PageCount, int Count)>();
            while (reader.Read())
            {
                found.Add((reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2)));
            }
            return found;
        }, cancellationToken);
    }

    public Task<List<string>> KnownUpcsAsync(string libraryId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command($"""
                SELECT substr(g.gtin, 1, 13) FROM book_gtin g JOIN book b ON b.id = g.book_id
                WHERE b.library_id = $l AND b.deleted_date IS NULL AND g.gtin LIKE '0%'
                UNION
                SELECT substr(bc.code, 1, 13) FROM book_barcode bc JOIN book b ON b.id = bc.book_id
                WHERE b.library_id = $l AND b.deleted_date IS NULL AND bc.result = '{BarcodeResults.Found}' AND bc.code LIKE '0%'
                """);
            command.P("$l", libraryId);
            var codes = new List<string>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                codes.Add(reader.GetString(0));
            }
            return codes;
        }, cancellationToken);
    }

    /// <summary>The stored search of a book, null when it was never searched (or, with a file state, made of another state)</summary>
    public Task<OcrScanState?> GetAsync(string bookId, CancellationToken cancellationToken = default, long? fileSize = null, DateTime? fileLastModified = null)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT result, isbn, page, line, pages, seconds, scanned_date, reader_version, code, code_page, read_pages, failed_pages FROM book_ocr
                WHERE book_id = $b AND ($size IS NULL OR file_size = $size) AND ($mod IS NULL OR file_last_modified = $mod)
                """);
            command.P("$b", bookId).P("$size", fileSize).P("$mod", fileLastModified);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new OcrScanState(reader.GetString(0), reader.StrOrNull(1), reader.IsDBNull(2) ? null : reader.GetInt32(2), reader.StrOrNull(3), reader.GetInt32(4),
                    reader.GetDouble(5), reader.Time(6), reader.GetInt32(7), reader.StrOrNull(8), reader.IsDBNull(9) ? null : reader.GetInt32(9))
                {
                    ReadPages = PageList(reader.StrOrNull(10)),
                    FailedPages = PageList(reader.StrOrNull(11)),
                }
                : null;
        }, cancellationToken);
    }

    /// <summary>
    /// What earlier searches of this file state kept per page: the lines of pages read with <paramref name="readVersion"/>, and the
    /// pages turned down by the text page test of <paramref name="textVersion"/>
    /// </summary>
    public Task<Dictionary<int, OcrPageText>> GetPagesAsync(string bookId, long fileSize, DateTime fileLastModified, int readVersion, int textVersion,
        CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT p.page, p.version, p.lines FROM book_ocr_page p
                JOIN book_ocr o ON o.book_id = p.book_id
                WHERE p.book_id = $b AND o.file_size = $size AND o.file_last_modified = $mod
                  AND ((p.lines IS NOT NULL AND p.version = $read) OR (p.lines IS NULL AND p.version = $text))
                """);
            command.P("$b", bookId).P("$size", fileSize).P("$mod", fileLastModified).P("$read", readVersion).P("$text", textVersion);
            var pages = new Dictionary<int, OcrPageText>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var page = reader.GetInt32(0);
                pages[page] = new OcrPageText(page, reader.GetInt32(1), reader.IsDBNull(2) ? null : OcrPageLines.Unpack(reader.GetFieldValue<byte[]>(2)));
            }
            return pages;
        }, cancellationToken);
    }

    /// <summary>
    /// Stores the result of a search of the file state <paramref name="fileSize"/>/<paramref name="fileLastModified"/> (nothing is
    /// stored when the file changed meanwhile: the book is read again). With an ISBN the book's ISBN is set with the source
    /// <c>OCR</c>, but only while it has none and it is not locked (an ISBN from the file, a barcode or a user always wins). True
    /// when the ISBN was set. The barcode number goes to <c>book_gtin</c> with the source <c>OCR</c> (or the earlier one is removed).
    /// </summary>
    public Task<bool> SaveAsync(string bookId, long fileSize, DateTime fileLastModified, int readerVersion, OcrScan scan,
        CancellationToken cancellationToken = default) =>
        database.WriteAsync(session => Save(session, bookId, fileSize, fileLastModified, readerVersion, scan), cancellationToken);

    /// <summary><see cref="SaveAsync"/> in a write session (also used by <see cref="KnownIdentificationRepository"/>)</summary>
    internal static bool Save(DbSession session, string bookId, long fileSize, DateTime fileLastModified, int readerVersion, OcrScan scan)
    {
        var now = session.Now();
        var save = session.Command("""
            INSERT INTO book_ocr (book_id, file_size, file_last_modified, reader_version, result, isbn, page, line, pages, seconds, scanned_date, code, code_page,
                read_pages, failed_pages)
            SELECT id, file_size, file_last_modified, $v, $r, $isbn, $p, $line, $pages, $seconds, $now, $code, $cp, $read, $failed FROM book
            WHERE id = $b AND file_size = $size AND file_last_modified = $mod
            ON CONFLICT (book_id) DO UPDATE SET file_size = excluded.file_size, file_last_modified = excluded.file_last_modified,
                reader_version = excluded.reader_version, result = excluded.result, isbn = excluded.isbn, page = excluded.page,
                line = excluded.line, pages = excluded.pages, seconds = excluded.seconds, scanned_date = excluded.scanned_date,
                code = excluded.code, code_page = excluded.code_page, read_pages = excluded.read_pages, failed_pages = excluded.failed_pages
            """);
        save.P("$v", readerVersion).P("$r", scan.Result).P("$isbn", scan.Isbn).P("$p", scan.Page).P("$line", scan.Line).P("$pages", scan.Pages)
            .P("$seconds", Math.Round(scan.Seconds, 2)).P("$now", now).P("$b", bookId).P("$size", fileSize).P("$mod", fileLastModified)
            .P("$code", scan.Code).P("$cp", scan.CodePage).P("$read", PageList(scan.ReadPages)).P("$failed", PageList(scan.FailedPages));
        // the pages kept belong to one file state: those of another go
        var sameFile = session.Command("SELECT COUNT(*) FROM book_ocr WHERE book_id = $b AND file_size = $size AND file_last_modified = $mod");
        sameFile.P("$b", bookId).P("$size", fileSize).P("$mod", fileLastModified);
        var keepPages = sameFile.ScalarLong() > 0;
        if (save.ExecuteNonQuery() == 0)
        {
            return false;
        }
        if (!keepPages)
        {
            var drop = session.Command("DELETE FROM book_ocr_page WHERE book_id = $b");
            drop.P("$b", bookId);
            drop.ExecuteNonQuery();
        }
        foreach (var page in scan.PageTexts)
        {
            var keep = session.Command("""
                INSERT INTO book_ocr_page (book_id, page, version, lines) VALUES ($b, $p, $v, $lines)
                ON CONFLICT (book_id, page) DO UPDATE SET version = excluded.version, lines = excluded.lines
                """);
            keep.P("$b", bookId).P("$p", page.Page).P("$v", page.Version).P("$lines", page.Lines is null ? null : OcrPageLines.Pack(page.Lines));
            keep.ExecuteNonQuery();
        }
        // the barcode number read as text: duplicates and the UPC lookup see it like a scanned barcode's
        Writes.SetGtin(session, bookId, IsbnSources.Ocr, scan.Code);
        // every ISBN of the page: the book's other ISBNs beside the primary one (docs/isbn-lookup.md, "Several ISBNs")
        var isbnsChanged = Writes.SetIsbns(session, bookId, IsbnSources.Ocr, scan.Isbn is null ? [] : scan.Isbns.Count > 0 ? scan.Isbns : [scan.Isbn]);
        var applied = scan.Isbn is not null && Apply(session, bookId, scan.Isbn, now);
        if (applied || isbnsChanged)
        {
            Writes.Log(session, ChangeKind.Book, bookId);
            Writes.IndexBook(session, bookId);
        }
        return applied;
    }

    /// <summary>
    /// Forgets the stored search of a book, so the next search of its library reads it again (when it still needs one); false when it
    /// had none
    /// </summary>
    public Task<bool> ForgetAsync(string bookId, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var pages = session.Command("DELETE FROM book_ocr_page WHERE book_id = $b");
            pages.P("$b", bookId);
            pages.ExecuteNonQuery();
            var command = session.Command("DELETE FROM book_ocr WHERE book_id = $b");
            command.P("$b", bookId);
            return command.ExecuteNonQuery() > 0;
        }, cancellationToken);
    }

    /// <summary>Page numbers as stored: comma-separated, null for none</summary>
    private static string? PageList(IReadOnlyList<int> pages) => pages.Count == 0 ? null : string.Join(',', pages);

    internal static List<int> PageList(string? stored) =>
        stored is null ? [] : [.. stored.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(page => int.Parse(page, CultureInfo.InvariantCulture))];

    /// <summary>Sets the book's ISBN read by the OCR while it has none (or one matched by title) and it is not locked</summary>
    private static bool Apply(DbSession session, string bookId, string isbn, DateTime now)
    {
        var apply = session.Command($"""
            UPDATE book_metadata SET isbn = $isbn, isbn_source = '{IsbnSources.Ocr}', last_modified_date = $now
            WHERE book_id = $b AND (isbn = '' OR isbn_source = '{IsbnSources.Matched}') AND isbn_lock = 0
            """);
        apply.P("$isbn", isbn).P("$now", now).P("$b", bookId);
        if (apply.ExecuteNonQuery() == 0)
        {
            return false;
        }
        var touch = session.Command("UPDATE book SET last_modified_date = $now WHERE id = $b");
        touch.P("$now", now).P("$b", bookId);
        touch.ExecuteNonQuery();
        return true;
    }
}
