using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// The background title search's storage (library option <c>matchIsbnByTitle</c>, docs/isbn-lookup.md, "Matching by title"): which
/// books wait for a search, the result of each search (<c>book_title_match</c>), and the ISBN of a sure match.
/// </summary>
public sealed class TitleMatchRepository(Database database) : ITitleMatchRepository
{
    private const string PendingFrom = """
        FROM book b
        JOIN library l ON l.id = b.library_id
        JOIN media md ON md.book_id = b.id
        JOIN book_metadata bm ON bm.book_id = b.id
        LEFT JOIN book_comicinfo ci ON ci.book_id = b.id
        LEFT JOIN book_barcode bc ON bc.book_id = b.id
        LEFT JOIN book_ocr bo ON bo.book_id = b.id
        LEFT JOIN book_title_match tm ON tm.book_id = b.id
        """;

    /// <summary>
    /// A book that waits for a title search (aliases of <see cref="PendingFrom"/>; parameters $bv and $ov: the reader versions of the
    /// barcode and the OCR search, $failed and $none: the cut-off times for retries). The barcode and OCR conditions are the negations
    /// of their own waiting lists (<see cref="BarcodeRepository.Pending"/>, <see cref="OcrRepository.Pending"/>), so a book waits here
    /// only once neither search would still read it.
    /// </summary>
    private static readonly string Pending = $"""
        {BarcodeRepository.InCatalogue}
        AND bm.isbn = '' AND bm.isbn_lock = 0 AND COALESCE(ci.gtin, '') = ''
        AND NOT {UpcSql.BookHasCode("1 = 1")}
        AND (l.import_barcode_isbn = 0 OR NOT ({BarcodeRepository.Pending("$bv")}))
        AND (l.import_ocr_isbn = 0 OR NOT ({OcrRepository.Pending("$ov", "$bv")}))
        AND (tm.book_id IS NULL
             OR (tm.result = '{TitleMatchResults.Failed}' AND tm.searched_date < $failed)
             OR (tm.result IN ('{TitleMatchResults.None}', '{TitleMatchResults.Skipped}') AND tm.searched_date < $none))
        """;

    public Task<List<string>> ListPendingAsync(string libraryId, int barcodeVersion, int ocrVersion, DateTime retryFailedBefore, DateTime retryNoneBefore, int limit,
        CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command($"SELECT b.id {PendingFrom} WHERE b.library_id = $l AND {Pending} ORDER BY b.id LIMIT $limit");
            command.P("$l", libraryId).P("$bv", barcodeVersion).P("$ov", ocrVersion).P("$failed", retryFailedBefore).P("$none", retryNoneBefore)
                .P("$limit", Math.Max(1, limit));
            var ids = new List<string>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                ids.Add(reader.GetString(0));
            }
            return ids;
        }, cancellationToken);
    }

    public Task RecordAsync(string bookId, string result, string? isbn, double? score, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            Record(session, bookId, result, isbn, score);
            return true;
        }, cancellationToken);

    public Task<bool> ApplyAsync(string bookId, string isbn, double score, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var now = session.Now();
            var apply = session.Command($"""
                UPDATE book_metadata SET isbn = $isbn, isbn_source = '{IsbnSources.Matched}', last_modified_date = $now
                WHERE book_id = $b AND isbn = '' AND isbn_lock = 0
                  AND NOT EXISTS (SELECT 1 FROM book_comicinfo ci WHERE ci.book_id = $b AND COALESCE(ci.gtin, '') <> '')
                  AND NOT EXISTS (SELECT 1 FROM book_gtin g WHERE g.book_id = $b)
                """);
            apply.P("$isbn", isbn).P("$now", now).P("$b", bookId);
            if (apply.ExecuteNonQuery() == 0)
            {
                Record(session, bookId, TitleMatchResults.None, isbn, score);
                return false;
            }
            var touch = session.Command("UPDATE book SET last_modified_date = $now WHERE id = $b");
            touch.P("$now", now).P("$b", bookId);
            touch.ExecuteNonQuery();
            Writes.Log(session, ChangeKind.Book, bookId);
            Writes.IndexBook(session, bookId);
            Record(session, bookId, TitleMatchResults.Matched, isbn, score);
            return true;
        }, cancellationToken);

    public Task<Dictionary<string, BookTitleMatch>> SeriesResultsAsync(string seriesId, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT t.book_id, t.result, t.isbn, t.score, t.searched_date
                FROM book_title_match t JOIN book b ON b.id = t.book_id
                WHERE b.series_id = $s AND b.deleted_date IS NULL
                """);
            command.P("$s", seriesId);
            var results = new Dictionary<string, BookTitleMatch>(StringComparer.Ordinal);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                results[reader.GetString(0)] = new BookTitleMatch(reader.GetString(0), reader.GetString(1), reader.StrOrNull(2),
                    reader.IsDBNull(3) ? null : reader.GetDouble(3), reader.Time(4));
            }
            return results;
        }, cancellationToken);

    private static void Record(DbSession session, string bookId, string result, string? isbn, double? score)
    {
        var command = session.Command("""
            INSERT INTO book_title_match (book_id, result, isbn, score, searched_date)
            SELECT id, $r, $i, $s, $now FROM book WHERE id = $b
            ON CONFLICT (book_id) DO UPDATE SET result = excluded.result, isbn = excluded.isbn, score = excluded.score, searched_date = excluded.searched_date
            """);
        command.P("$b", bookId).P("$r", result).P("$i", isbn).P("$s", score).P("$now", session.Now());
        command.ExecuteNonQuery();
    }
}
