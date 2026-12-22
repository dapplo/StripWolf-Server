using StripWolf.Formats.Ocr;
using StripWolf.Helpers;
using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// Identification results by book file (docs/identification-file.md): what this server's barcode search and OCR found, read for an
/// identification file, and the records of uploaded files (<c>known_identification</c>), which books with the same file hash take
/// over through the same writes as the searches' own results (<see cref="BarcodeRepository.Save"/>, <see cref="OcrRepository.Save"/>).
/// </summary>
public sealed class KnownIdentificationRepository(Database database) : IKnownIdentificationRepository
{
    /// <inheritdoc />
    public Task<List<KnownIdentification>> ListOwnAsync(string? afterHash, int limit, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            // one book per hash (copies hold the same file); the results must be of the file state the book has now
            var command = session.Command($"""
                SELECT b.file_hash, b.id,
                       bc.reader_version, bc.result, bc.code, bc.page,
                       bo.reader_version, bo.result, bo.isbn, bo.page, bo.line, bo.pages, bo.seconds, bo.code, bo.code_page, bo.read_pages, bo.failed_pages
                FROM book b
                LEFT JOIN book_barcode bc ON bc.book_id = b.id AND bc.file_size = b.file_size AND bc.file_last_modified = b.file_last_modified
                    AND bc.result <> '{BarcodeResults.Failed}'
                LEFT JOIN book_ocr bo ON bo.book_id = b.id AND bo.file_size = b.file_size AND bo.file_last_modified = b.file_last_modified
                    AND bo.result <> '{OcrResults.Failed}'
                WHERE b.file_hash > $after AND b.deleted_date IS NULL AND (bc.book_id IS NOT NULL OR bo.book_id IS NOT NULL)
                ORDER BY b.file_hash, b.id
                LIMIT $n
                """);
            command.P("$after", afterHash ?? "").P("$n", limit);
            var found = new List<(string Hash, string BookId, KnownBarcode? Barcode, int? OcrVersion, OcrScan? Ocr)>();
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    var hash = reader.GetString(0);
                    if (found.Count > 0 && found[^1].Hash == hash)
                    {
                        continue;
                    }
                    var barcode = reader.IsDBNull(2) ? null : new KnownBarcode(reader.GetInt32(2), reader.GetString(3), reader.StrOrNull(4), reader.GetInt32(5));
                    OcrScan? ocr = null;
                    if (!reader.IsDBNull(6))
                    {
                        ocr = new OcrScan(reader.GetString(7), reader.StrOrNull(8), reader.IntOrNull(9), reader.StrOrNull(10), reader.GetInt32(11), reader.GetDouble(12),
                            reader.StrOrNull(13), reader.IntOrNull(14))
                        {
                            ReadPages = OcrRepository.PageList(reader.StrOrNull(15)),
                            FailedPages = OcrRepository.PageList(reader.StrOrNull(16)),
                        };
                    }
                    found.Add((hash, reader.GetString(1), barcode, reader.IntOrNull(6), ocr));
                }
            }
            var list = new List<KnownIdentification>(found.Count);
            foreach (var (hash, bookId, barcode, ocrVersion, ocr) in found)
            {
                KnownOcr? known = null;
                if (ocr is not null)
                {
                    known = new KnownOcr(ocrVersion!.Value, ocr with { Isbns = OcrIsbns(session, bookId), PageTexts = KeptPages(session, bookId) });
                }
                list.Add(new KnownIdentification(hash, barcode, known));
            }
            return list;
        }, cancellationToken);
    }

    /// <summary>The ISBNs the OCR found for a book, the primary one first</summary>
    private static List<string> OcrIsbns(DbSession session, string bookId)
    {
        var command = session.Command($"SELECT isbn FROM book_isbn WHERE book_id = $b AND source = '{IsbnSources.Ocr}' ORDER BY position");
        command.P("$b", bookId);
        var isbns = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            isbns.Add(reader.GetString(0));
        }
        return isbns;
    }

    /// <summary>The pages kept of a book's OCR searches (of the file state of its <c>book_ocr</c> row, which the caller checked)</summary>
    private static List<OcrPageText> KeptPages(DbSession session, string bookId)
    {
        var command = session.Command("SELECT page, version, lines FROM book_ocr_page WHERE book_id = $b ORDER BY page");
        command.P("$b", bookId);
        var pages = new List<OcrPageText>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            pages.Add(new OcrPageText(reader.GetInt32(0), reader.GetInt32(1), reader.IsDBNull(2) ? null : OcrPageLines.Unpack(reader.GetFieldValue<byte[]>(2))));
        }
        return pages;
    }

    /// <inheritdoc />
    public Task<List<KnownLookup>> ListLookupsAsync((string Code, string Source)? after, int limit, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command($"""
                SELECT isbn, source, result, record, looked_up_date FROM isbn_lookup
                WHERE (isbn, source) > ($i, $s) AND result <> '{IsbnLookupResults.Failed}'
                ORDER BY isbn, source
                LIMIT $n
                """);
            command.P("$i", after?.Code ?? "").P("$s", after?.Source ?? "").P("$n", limit);
            var list = new List<KnownLookup>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new KnownLookup(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.StrOrNull(3), reader.Time(4)));
            }
            return list;
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task StoreAsync(IReadOnlyList<KnownRecord> records, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var now = session.Now();
            foreach (var record in records)
            {
                var command = session.Command("""
                    INSERT INTO known_identification (file_hash, has_barcode, has_ocr, record, imported_date) VALUES ($h, $b, $o, $r, $now)
                    ON CONFLICT (file_hash) DO UPDATE SET has_barcode = excluded.has_barcode, has_ocr = excluded.has_ocr, record = excluded.record,
                        imported_date = excluded.imported_date
                    """);
                command.P("$h", record.FileHash).P("$b", record.HasBarcode).P("$o", record.HasOcr).P("$r", record.Record).P("$now", now);
                command.ExecuteNonQuery();
            }
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<int> StoreLookupsAsync(IReadOnlyList<KnownLookup> lookups, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var stored = 0;
            foreach (var lookup in lookups)
            {
                var command = session.Command($"""
                    INSERT INTO isbn_lookup (isbn, source, result, record, looked_up_date) VALUES ($i, $s, $r, $rec, $d)
                    ON CONFLICT (isbn, source) DO UPDATE SET result = excluded.result, record = excluded.record, looked_up_date = excluded.looked_up_date
                    WHERE isbn_lookup.result = '{IsbnLookupResults.Failed}' OR isbn_lookup.looked_up_date < excluded.looked_up_date
                    """);
                command.P("$i", lookup.Code).P("$s", lookup.Source).P("$r", lookup.Result).P("$rec", lookup.Record).P("$d", lookup.LookedUp);
                stored += command.ExecuteNonQuery();
            }
            return stored;
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<List<KnownMatch>> ListMatchesAsync(string libraryId, string? afterBookId, int limit, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            // a barcode result for a book the barcode search would read, an OCR result for a book that needs an ISBN, whether the
            // library searches or not (the results cost nothing); neither over a result the book has of its own for the file state it
            // has now (a search of this server wins)
            var barcode = $"""
                (k.has_barcode = 1 AND {BarcodeRepository.Pending("0")}
                 AND (bc.book_id IS NULL OR bc.file_size <> b.file_size OR bc.file_last_modified <> b.file_last_modified))
                """;
            var text = $"""
                (k.has_ocr = 1 AND {BarcodeRepository.InCatalogue}
                 AND (bm.isbn = '' OR bm.isbn_source = '{IsbnSources.Matched}') AND bm.isbn_lock = 0 AND COALESCE(ci.gtin, '') = ''
                 AND (bo.book_id IS NULL OR bo.file_size <> b.file_size OR bo.file_last_modified <> b.file_last_modified))
                """;
            var command = session.Command($"""
                SELECT b.id, b.file_size, b.file_last_modified, k.record, {barcode}, {text}
                FROM book b
                JOIN known_identification k ON k.file_hash = b.file_hash
                JOIN media md ON md.book_id = b.id
                JOIN book_metadata bm ON bm.book_id = b.id
                LEFT JOIN book_comicinfo ci ON ci.book_id = b.id
                LEFT JOIN book_barcode bc ON bc.book_id = b.id
                LEFT JOIN book_ocr bo ON bo.book_id = b.id
                WHERE b.library_id = $l AND b.file_hash <> '' AND b.id > $after AND ({barcode} OR {text})
                ORDER BY b.id
                LIMIT $n
                """);
            command.P("$l", libraryId).P("$after", afterBookId ?? "").P("$n", limit);
            var list = new List<KnownMatch>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new KnownMatch(reader.GetString(0), reader.GetInt64(1), reader.Time(2), reader.GetFieldValue<byte[]>(3), reader.Bool(4), reader.Bool(5)));
            }
            return list;
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<int> ApplyAsync(IReadOnlyList<KnownApply> results, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var isbns = 0;
            foreach (var result in results)
            {
                var isbn = false;
                if (result.Barcode is { } barcode)
                {
                    isbn |= BarcodeRepository.Save(session, result.BookId, result.FileSize, result.FileLastModified, barcode.ReaderVersion, barcode.Result, barcode.Code,
                        barcode.Page, result.BarcodeIsbn);
                }
                if (result.Ocr is { } ocr)
                {
                    isbn |= OcrRepository.Save(session, result.BookId, result.FileSize, result.FileLastModified, ocr.ReaderVersion, ocr.Scan);
                }
                if (isbn)
                {
                    isbns++;
                }
            }
            return isbns;
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<KnownIdentificationCounts> CountAsync(CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command($"""
                SELECT COUNT(*), COALESCE(SUM(has_barcode), 0), COALESCE(SUM(has_ocr), 0), MAX(imported_date),
                       (SELECT COUNT(*) FROM book b JOIN known_identification k ON k.file_hash = b.file_hash
                        JOIN media md ON md.book_id = b.id WHERE b.file_hash <> '' AND {BarcodeRepository.InCatalogue})
                FROM known_identification
                """);
            using var reader = command.ExecuteReader();
            reader.Read();
            return new KnownIdentificationCounts(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(4), reader.TimeOrNull(3));
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task ClearAsync(CancellationToken cancellationToken = default) =>
        database.WriteAsync(session => { session.Exec("DELETE FROM known_identification"); }, cancellationToken);

    /// <inheritdoc />
    public Task ForgetAsync(string bookId, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var command = session.Command("DELETE FROM known_identification WHERE file_hash = (SELECT file_hash FROM book WHERE id = $b AND file_hash <> '')");
            command.P("$b", bookId);
            command.ExecuteNonQuery();
        }, cancellationToken);
    }
}
