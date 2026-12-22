using StripWolf.Formats.Identifiers;
using StripWolf.Formats.Images;
using StripWolf.Formats.Metadata;
using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// State of the barcode scan of last pages (library option <c>importBarcodeIsbn</c>, docs/architecture.md, "Barcodes"): which books
/// still need it, and the result of each scan with the file state and the reader version it was made with. A book needs a scan
/// when it is READY with pages, part of the catalogue (not ignored, not hidden by a replacement), has no ISBN (or one picked from a
/// catalogue search, which the printing's own barcode replaces; none locked) and no GTIN in its ComicInfo.xml, and either was never
/// scanned, its file changed since, or nothing was found by an older reader.
/// </summary>
public sealed class BarcodeRepository(Database database) : IBarcodeRepository
{
    /// <summary>The books that need a scan (aliases b, md, bm, ci, bc; the reader version is <paramref name="version"/>)</summary>
    internal static string Pending(string version) => $"""
        {InCatalogue}
        AND (bm.isbn = '' OR bm.isbn_source = '{IsbnSources.Matched}') AND bm.isbn_lock = 0 AND COALESCE(ci.gtin, '') = ''
        AND (bc.book_id IS NULL OR bc.file_size <> b.file_size OR bc.file_last_modified <> b.file_last_modified
             OR (bc.result <> '{BarcodeResults.Found}' AND NOT {Current(version)}))
        """;

    /// <summary>
    /// The stored search (alias bc, of the book b with its media md) is as good as one by reader <paramref name="version"/>: made by
    /// it, or by an earlier one, when <see cref="BarcodePages.AddedPagesVersion"/> is the current one, that would have read the book the
    /// same way: its last page is taken for the back cover as before (<see cref="MayHaveAddedPages"/>) and, for the reader before
    /// <see cref="BarcodePages.LargePagesVersion"/>, none of its barcode pages (<see cref="BarcodePages"/>: the covers and pages 2 and
    /// 3) is read at a larger size since (<see cref="BarcodePages.IsReadLarger"/>). So a new version reads again only the books it can
    /// change, not the whole library. Shared with <see cref="OcrRepository"/> (the OCR waits for the current barcode search).
    /// </summary>
    internal static string Current(string version) => $"""
        (bc.reader_version >= {version}
         OR (bc.reader_version >= {BarcodePages.LargePagesVersion - 1} AND {version} = {BarcodePages.AddedPagesVersion} AND NOT {MayHaveAddedPages}
             AND (bc.reader_version >= {BarcodePages.LargePagesVersion} OR NOT EXISTS (
                 SELECT 1 FROM media_page lp
                 WHERE lp.book_key = b.book_key AND lp.number IN (1, 2, 3, md.page_count) AND ({ReadLarger("MAX(COALESCE(lp.width, 0), COALESCE(lp.height, 0))")})))))
        """;

    /// <summary>
    /// The last page of a book (aliases b, md) may not be its back cover (<see cref="BookCovers.BackCoverCandidates"/>): it is marked
    /// as an advertisement, deleted or skipped, or its shape differs from page 1's (<see cref="BookCovers.HasShapeOf"/>)
    /// </summary>
    internal static readonly string MayHaveAddedPages = $"""
        EXISTS (
            SELECT 1 FROM media_page ep JOIN media_page fp ON fp.book_key = ep.book_key AND fp.number = 1
            WHERE ep.book_key = b.book_key AND ep.number = md.page_count AND ep.number > 2
              AND (ep.page_type LIKE '%{ComicPageTypes.Advertisement}%' OR ep.page_type LIKE '%{ComicPageTypes.Deleted}%'
                   OR ABS(ep.width * fp.height - fp.width * ep.height) * 100 > fp.width * ep.height * {BookCovers.ShapeTolerancePercent}
                   OR {PageHashSql.Skipped("ep")} = 1))
        """;

    /// <summary><see cref="BarcodePages.IsReadLarger"/> for a long edge in SQL</summary>
    internal static string ReadLarger(string longEdge) =>
        string.Join(" OR ", BarcodePages.LargerRanges.Select(range => $"{longEdge} BETWEEN {range.From} AND {range.To}"));

    /// <summary>
    /// A book a search may count (aliases b, md): READY with pages and part of the catalogue (not ignored, not hidden by a
    /// replacement). Shared with <see cref="OcrRepository"/>.
    /// </summary>
    internal const string InCatalogue = """
        b.deleted_date IS NULL AND b.ignored_reason IS NULL AND md.status = 'READY' AND md.page_count > 0
        AND NOT EXISTS (SELECT 1 FROM book sup WHERE sup.supersedes_book_id = b.id AND sup.deleted_date IS NULL)
        """;

    /// <summary>
    /// A book of the catalogue whose last page was searched already (aliases b, md, bm, ci, bc): by the current reader or with a
    /// barcode found, at the file state it has now, and its ISBN does not come from the file (a ComicInfo ISBN or GTIN makes the
    /// search moot). The row belongs to the book id, which a move or rename keeps, so a moved book stays counted.
    /// </summary>
    internal static string Searched(string version) => $"""
        {InCatalogue}
        AND bm.isbn_source <> '{IsbnSources.ComicInfo}' AND COALESCE(ci.gtin, '') = ''
        AND bc.book_id IS NOT NULL AND bc.file_size = b.file_size AND bc.file_last_modified = b.file_last_modified
        AND (bc.result = '{BarcodeResults.Found}' OR {Current(version)})
        """;

    private const string PendingFrom = """
        FROM book b
        JOIN media md ON md.book_id = b.id
        JOIN book_metadata bm ON bm.book_id = b.id
        LEFT JOIN book_comicinfo ci ON ci.book_id = b.id
        LEFT JOIN book_barcode bc ON bc.book_id = b.id
        """;

    /// <summary>The ids of the books of a library that need a scan by reader <paramref name="readerVersion"/>, in id order (oldest first)</summary>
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

    /// <summary>Books that need a scan per library (libraries without such books are left out)</summary>
    public Task<Dictionary<string, int>> CountPendingAsync(int readerVersion, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command($"SELECT b.library_id, COUNT(*) {PendingFrom} WHERE {Pending("$v")} GROUP BY b.library_id");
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

    /// <summary>The barcode the search found in the book (code and 1-based page); null when it found none or never ran</summary>
    public Task<(string Code, int Page)?> GetFoundAsync(string bookId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync<(string, int)?>(session =>
        {
            var command = session.Command("SELECT code, page FROM book_barcode WHERE book_id = $b AND result = $r AND code IS NOT NULL AND code <> ''");
            command.P("$b", bookId).P("$r", BarcodeResults.Found);
            using var reader = command.ExecuteReader();
            return reader.Read() ? (reader.GetString(0), reader.Int(1)) : null;
        }, cancellationToken);
    }

    /// <summary>Where the barcode search of a library stands by reader <paramref name="readerVersion"/> (searched, found, still to search)</summary>
    public Task<IsbnSearchCounts> CountAsync(string libraryId, int readerVersion, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command($"""
                SELECT COALESCE(SUM(CASE WHEN {Searched("$v")} THEN 1 ELSE 0 END), 0),
                       COALESCE(SUM(CASE WHEN {Searched("$v")} AND bm.isbn_source = '{IsbnSources.Barcode}' THEN 1 ELSE 0 END), 0),
                       COALESCE(SUM(CASE WHEN {Searched("$v")} AND bm.isbn = '' AND EXISTS (SELECT 1 FROM book_gtin g WHERE g.book_id = b.id AND g.source = '{IsbnSources.Barcode}' AND {UpcSql.IsUpc}) THEN 1 ELSE 0 END), 0),
                       COALESCE(SUM(CASE WHEN {Pending("$v")} THEN 1 ELSE 0 END), 0)
                {PendingFrom} WHERE b.library_id = $l AND b.deleted_date IS NULL
                """);
            command.P("$l", libraryId).P("$v", readerVersion);
            using var reader = command.ExecuteReader();
            reader.Read();
            return new IsbnSearchCounts(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(3), reader.GetInt32(2));
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<int?> NoneByVersionAsync(string bookId, long fileSize, DateTime fileLastModified, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command($"""
                SELECT reader_version FROM book_barcode
                WHERE book_id = $b AND result = '{BarcodeResults.None}' AND file_size = $size AND file_last_modified = $mod
                """);
            command.P("$b", bookId).P("$size", fileSize).P("$mod", fileLastModified);
            return command.ExecuteScalar() is long version ? (int?)version : null;
        }, cancellationToken);
    }

    /// <summary>
    /// Stores the result of a scan of the file state <paramref name="fileSize"/>/<paramref name="fileLastModified"/> (nothing is stored
    /// when the file changed meanwhile: the book is scanned again). With an <paramref name="isbn"/> the book's ISBN is set with the
    /// source <c>BARCODE</c>, but only while it has none and it is not locked (an ISBN from the file or a user always wins). True when
    /// the ISBN was set.
    /// </summary>
    public Task<bool> SaveAsync(string bookId, long fileSize, DateTime fileLastModified, int readerVersion, string result, string? code, int page, string? isbn,
        CancellationToken cancellationToken = default) =>
        database.WriteAsync(session => Save(session, bookId, fileSize, fileLastModified, readerVersion, result, code, page, isbn), cancellationToken);

    /// <summary><see cref="SaveAsync"/> in a write session (also used by <see cref="KnownIdentificationRepository"/>)</summary>
    internal static bool Save(DbSession session, string bookId, long fileSize, DateTime fileLastModified, int readerVersion, string result, string? code, int page,
        string? isbn)
    {
        var now = session.Now();
        var save = session.Command("""
            INSERT INTO book_barcode (book_id, file_size, file_last_modified, reader_version, result, code, page, scanned_date)
            SELECT id, file_size, file_last_modified, $v, $r, $c, $p, $now FROM book WHERE id = $b AND file_size = $size AND file_last_modified = $mod
            ON CONFLICT (book_id) DO UPDATE SET file_size = excluded.file_size, file_last_modified = excluded.file_last_modified,
                reader_version = excluded.reader_version, result = excluded.result, code = excluded.code, page = excluded.page,
                scanned_date = excluded.scanned_date
            """);
        save.P("$v", readerVersion).P("$r", result).P("$c", code).P("$p", page).P("$now", now).P("$b", bookId).P("$size", fileSize).P("$mod", fileLastModified);
        if (save.ExecuteNonQuery() == 0)
        {
            return false;
        }
        Writes.SetGtin(session, bookId, IsbnSources.Barcode, result == BarcodeResults.Found ? code : null);
        if (isbn is null)
        {
            return false;
        }
        var apply = session.Command($"""
            UPDATE book_metadata SET isbn = $isbn, isbn_source = '{IsbnSources.Barcode}', last_modified_date = $now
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
        Writes.Log(session, ChangeKind.Book, bookId);
        Writes.IndexBook(session, bookId);
        return true;
    }
}
