using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Data.Sql;

namespace StripWolf.Server.Data.Repositories;

/// <summary>Results of a barcode scan (<c>book_barcode.result</c>)</summary>
public static class BarcodeResults
{
    /// <summary>An EAN-13 was read (an ISBN or another GTIN)</summary>
    public const string Found = "FOUND";

    /// <summary>The last page has no barcode the reader could read</summary>
    public const string None = "NONE";

    /// <summary>The last page could not be read (not decodable, too large, the file is gone)</summary>
    public const string Failed = "FAILED";
}

/// <summary>
/// State of the barcode scan of last pages (library option <c>importBarcodeIsbn</c>, docs/architecture.md, "Barcodes"): which books
/// still need it, and the result of each scan with the file state and the reader version it was made with. A book needs a scan
/// when it is READY with pages, part of the catalogue (not ignored, not hidden by a replacement), has no ISBN (and none locked) and
/// no GTIN in its ComicInfo.xml, and either was never scanned, its file changed since, or nothing was found by an older reader.
/// </summary>
public sealed class BarcodeRepository(Database database)
{
    /// <summary>The books that need a scan (aliases b, md, bm, ci, bc; the reader version is <paramref name="version"/>)</summary>
    internal static string Pending(string version) => $"""
        b.deleted_date IS NULL AND b.ignored_reason IS NULL AND md.status = 'READY' AND md.page_count > 0
        AND bm.isbn = '' AND bm.isbn_lock = 0 AND COALESCE(ci.gtin, '') = ''
        AND NOT EXISTS (SELECT 1 FROM book sup WHERE sup.supersedes_book_id = b.id AND sup.deleted_date IS NULL)
        AND (bc.book_id IS NULL OR bc.file_size <> b.file_size OR bc.file_last_modified <> b.file_last_modified
             OR (bc.result <> '{BarcodeResults.Found}' AND bc.reader_version < {version}))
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

    /// <summary>
    /// Stores the result of a scan of the file state <paramref name="fileSize"/>/<paramref name="fileLastModified"/> (nothing is stored
    /// when the file changed meanwhile: the book is scanned again). With an <paramref name="isbn"/> the book's ISBN is set with the
    /// source <c>BARCODE</c>, but only while it has none and it is not locked (an ISBN from the file or a user always wins). True when
    /// the ISBN was set.
    /// </summary>
    public Task<bool> SaveAsync(string bookId, long fileSize, DateTime fileLastModified, int readerVersion, string result, string? code, int page, string? isbn,
        CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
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
            if (save.ExecuteNonQuery() == 0 || isbn is null)
            {
                return false;
            }
            var apply = session.Command($"""
                UPDATE book_metadata SET isbn = $isbn, isbn_source = '{IsbnSources.Barcode}', last_modified_date = $now
                WHERE book_id = $b AND isbn = '' AND isbn_lock = 0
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
        }, cancellationToken);
    }
}
