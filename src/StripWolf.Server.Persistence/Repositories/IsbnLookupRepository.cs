using StripWolf.Server.Application.Persistence;
using System.Globalization;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// The ISBN lookup's storage (library option <c>lookupIsbnMetadata</c>, docs/isbn-lookup.md): the cache of catalogue answers per
/// ISBN and catalogue, which books still need a lookup, and filling a book's empty fields from the answer.
/// </summary>
public sealed class IsbnLookupRepository(Database database) : IIsbnLookupRepository
{
    /// <summary>
    /// The code a book is looked up by (aliases b, bm; parameter $upc): its ISBN; without one, when $upc is true, the issue UPC of its
    /// barcode or ComicInfo GTIN as kept in <c>book_gtin</c> (a North American EAN-13 + 5-digit add-on, <see cref="UpcSql.IsUpc"/>; the
    /// file's own GTIN first); else ''
    /// </summary>
    internal const string Code = $"""
        (CASE WHEN bm.isbn <> '' THEN bm.isbn WHEN $upc THEN COALESCE((SELECT g.gtin FROM book_gtin g WHERE g.book_id = b.id AND {UpcSql.IsUpc}
            ORDER BY g.source = 'COMICINFO' DESC LIMIT 1), '') ELSE '' END)
        """;

    /// <summary>The books that need a lookup (aliases b, bm, bl; parameters $upc, $failed and $none: the cut-off times for retries)</summary>
    private const string Pending = $"""
        b.deleted_date IS NULL AND b.ignored_reason IS NULL AND {Code} <> ''
        AND NOT EXISTS (SELECT 1 FROM book sup WHERE sup.supersedes_book_id = b.id AND sup.deleted_date IS NULL)
        AND (bl.book_id IS NULL OR bl.isbn <> {Code}
             OR (bl.result IN ('{IsbnLookupResults.Failed}', '{IsbnLookupResults.Partial}') AND bl.looked_up_date < $failed)
             OR (bl.result = '{IsbnLookupResults.None}' AND bl.looked_up_date < $none))
        """;

    private const string PendingFrom = """
        FROM book b
        JOIN book_metadata bm ON bm.book_id = b.id
        LEFT JOIN book_isbn_lookup bl ON bl.book_id = b.id
        """;

    /// <summary>
    /// The books of a library that need a lookup, with the code they are looked up by, oldest first: never looked up, the ISBN changed since, the last lookup
    /// failed before <paramref name="retryFailedBefore"/>, or found nothing before <paramref name="retryNoneBefore"/>; with
    /// <paramref name="withUpcs"/> also books without an ISBN that have an issue UPC
    /// </summary>
    public Task<List<(string Id, string Code)>> ListPendingAsync(string libraryId, DateTime retryFailedBefore, DateTime retryNoneBefore, bool withUpcs, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command($"SELECT b.id, {Code} {PendingFrom} WHERE b.library_id = $l AND {Pending} ORDER BY b.id");
            command.P("$l", libraryId).P("$failed", retryFailedBefore).P("$none", retryNoneBefore).P("$upc", withUpcs);
            var books = new List<(string, string)>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                books.Add((reader.GetString(0), reader.GetString(1)));
            }
            return books;
        }, cancellationToken);
    }

    /// <summary>Books that need a lookup per library, of the libraries with the option on (libraries without such books are left out)</summary>
    public Task<Dictionary<string, int>> CountPendingAsync(DateTime retryFailedBefore, DateTime retryNoneBefore, bool withUpcs, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command($"""
                SELECT b.library_id, COUNT(*) {PendingFrom} JOIN library l ON l.id = b.library_id
                WHERE l.lookup_isbn_metadata = 1 AND {Pending} GROUP BY b.library_id
                """);
            command.P("$failed", retryFailedBefore).P("$none", retryNoneBefore).P("$upc", withUpcs);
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
    /// The code (ISBN, or with <paramref name="withUpcs"/> an issue UPC for a book without one), file name and library of a book that
    /// may be looked up (not deleted, with a code), or null
    /// </summary>
    public Task<(string Isbn, string Name, string LibraryId)?> GetIsbnAsync(string bookId, bool withUpcs, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync<(string, string, string)?>(session =>
        {
            var command = session.Command($"""
                SELECT {Code}, b.name, b.library_id FROM book b JOIN book_metadata bm ON bm.book_id = b.id
                WHERE b.id = $b AND b.deleted_date IS NULL AND {Code} <> ''
                """);
            command.P("$b", bookId).P("$upc", withUpcs);
            using var reader = command.ExecuteReader();
            return reader.Read() ? (reader.GetString(0), reader.GetString(1), reader.GetString(2)) : null;
        }, cancellationToken);
    }

    public Task<IsbnChoice?> GetIsbnChoiceAsync(string bookId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync<IsbnChoice?>(session =>
        {
            var command = session.Command($"""
                SELECT bm.isbn, bm.number, bi.isbn FROM book b JOIN book_metadata bm ON bm.book_id = b.id
                JOIN book_isbn bi ON bi.book_id = b.id AND bi.source = '{IsbnSources.Ocr}'
                WHERE b.id = $b AND b.deleted_date IS NULL AND bm.isbn <> '' AND bm.isbn_source = '{IsbnSources.Ocr}' AND bm.isbn_lock = 0
                ORDER BY bi.position
                """);
            command.P("$b", bookId);
            string? primary = null, number = null;
            var others = new List<string>();
            var withPrimary = false;
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    primary = reader.GetString(0);
                    number = reader.GetString(1);
                    if (reader.GetString(2) == primary)
                    {
                        withPrimary = true;
                    }
                    else
                    {
                        others.Add(reader.GetString(2));
                    }
                }
            }
            // the primary ISBN must be one the OCR read with the others (a later edit of the ISBN is the person's)
            return primary is null || others.Count == 0 || !withPrimary ? null : new IsbnChoice([primary, .. others], number!);
        }, cancellationToken);
    }

    public Task<bool> SwitchIsbnAsync(string bookId, string from, string to, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var now = session.Now();
            var update = session.Command($"""
                UPDATE book_metadata SET isbn = $to, last_modified_date = $now
                WHERE book_id = $b AND isbn = $from AND isbn_source = '{IsbnSources.Ocr}' AND isbn_lock = 0
                  AND EXISTS (SELECT 1 FROM book_isbn WHERE book_id = $b AND source = '{IsbnSources.Ocr}' AND isbn = $to)
                """);
            update.P("$to", to).P("$now", now).P("$b", bookId).P("$from", from);
            if (update.ExecuteNonQuery() == 0)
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

    /// <summary>The ISBNs of the other books of a series (not deleted), at most 500</summary>
    public Task<List<string>> SeriesIsbnsAsync(string seriesId, string exceptBookId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT DISTINCT bm.isbn FROM book b JOIN book_metadata bm ON bm.book_id = b.id
                WHERE b.series_id = $s AND b.id <> $b AND b.deleted_date IS NULL AND bm.isbn <> '' LIMIT 500
                """);
            command.P("$s", seriesId).P("$b", exceptBookId);
            var isbns = new List<string>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                isbns.Add(reader.GetString(0));
            }
            return isbns;
        }, cancellationToken);
    }

    /// <summary>The cached answer of <paramref name="source"/> for <paramref name="isbn"/>, or null</summary>
    public Task<CachedLookup?> GetCachedAsync(string isbn, string source, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("SELECT result, record, looked_up_date FROM isbn_lookup WHERE isbn = $i AND source = $s");
            command.P("$i", isbn).P("$s", source);
            using var reader = command.ExecuteReader();
            return reader.Read() ? new CachedLookup(reader.GetString(0), reader.StrOrNull(1), reader.Time(2)) : null;
        }, cancellationToken);
    }

    /// <summary>Stores the answer of <paramref name="source"/> for <paramref name="isbn"/> (replacing an older one)</summary>
    public Task CacheAsync(string isbn, string source, string result, string? record, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var command = session.Command("""
                INSERT INTO isbn_lookup (isbn, source, result, record, looked_up_date) VALUES ($i, $s, $r, $rec, $now)
                ON CONFLICT (isbn, source) DO UPDATE SET result = excluded.result, record = excluded.record, looked_up_date = excluded.looked_up_date
                """);
            command.P("$i", isbn).P("$s", source).P("$r", result).P("$rec", record).P("$now", session.Now());
            command.ExecuteNonQuery();
            return true;
        }, cancellationToken);
    }

    /// <summary>Records a lookup that found nothing to fill (<see cref="IsbnLookupResults.None"/> or <see cref="IsbnLookupResults.Failed"/>)</summary>
    public Task RecordAsync(string bookId, string isbn, string result, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            Record(session, bookId, isbn, result, "", session.Now());
            return true;
        }, cancellationToken);
    }

    /// <summary>
    /// Fills the book's empty fields from <paramref name="input"/>, if the book still has the ISBN <paramref name="isbn"/> (else nothing
    /// is written: the next run looks up the new one), and records the lookup. Never overwrites a value from ComicInfo.xml, EPUB
    /// metadata or an edit, and never a locked field:
    /// <list type="bullet">
    /// <item>title: only while it is still the plain file name the scanner set (<c>book.name</c>, or <paramref name="placeholderTitle"/>:
    /// the readable file name when the name holds no title of its own); a title read from the file name stays</item>
    /// <item>summary: only while empty; release date: only while unset; authors: only while the book has none</item>
    /// <item>number: only while it is the position in the series (not imported, not locked, no number in the file name) and the
    /// catalogue's series matches the book's series title (a publisher's collection numbers its volumes differently)</item>
    /// <item>links: the catalogue pages are added when not there yet</item>
    /// <item>the series' publisher and language: only while empty</item>
    /// </list>
    /// Filled values are not locked, so a ComicInfo.xml added later still wins. Returns the names of the filled fields
    /// (<see cref="IsbnLookupFields"/>), or null when the book is gone or its ISBN changed.
    /// </summary>
    public Task<List<string>?> ApplyAsync(string bookId, string isbn, IsbnMetadataInput input, string? placeholderTitle = null,
        string result = IsbnLookupResults.Applied, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var filled = Fill(session, bookId, isbn, input, placeholderTitle);
            if (filled is null)
            {
                return null;
            }
            // "title:DNB,summary:GOOGLEBOOKS,links:DNB+GOOGLEBOOKS": the field and the catalogue it came from
            Record(session, bookId, isbn, result,
                string.Join(',', filled.Select(f => input.FieldSources.TryGetValue(f, out var source) ? f + ":" + source : f)), session.Now());
            return filled;
        }, cancellationToken);
    }

    /// <summary>
    /// Fills the book's empty fields from <paramref name="input"/> by the rules of <see cref="ApplyAsync"/>, in the caller's transaction;
    /// with <paramref name="code"/>, only while the book is still looked up by it. Returns the filled fields, or null when the book is
    /// gone or its code changed. Also used for a book matched to a catalogue's issue (docs/isbn-lookup.md, "Find in catalogue").
    /// </summary>
    internal static List<string>? Fill(DbSession session, string bookId, string? code, IsbnMetadataInput input, string? placeholderTitle)
    {
        var current = session.Command($"""
            SELECT b.name, b.series_id, {Code}, bm.title, bm.title_lock, bm.summary, bm.summary_lock, bm.number_lock, bm.number_sort_lock,
                   bm.number_source, bm.release_date, bm.release_date_lock, bm.authors_lock, bm.links_lock,
                   EXISTS (SELECT 1 FROM book_author a WHERE a.book_id = b.id),
                   sm.title, sm.publisher, sm.publisher_lock, sm.language, sm.language_lock, b.file_number
            FROM book b JOIN book_metadata bm ON bm.book_id = b.id JOIN series_metadata sm ON sm.series_id = b.series_id
            WHERE b.id = $b AND b.deleted_date IS NULL
            """);
        // the code the book is looked up by now: a book that got an ISBN since its UPC was looked up is left to the next run
        current.P("$b", bookId).P("$upc", true);
        string name, seriesId, title, summary, seriesTitle, publisher, language;
        bool titleLock, summaryLock, numberLock, numberSortLock, numberImported, releaseSet, releaseLock, authorsLock, linksLock, hasAuthors,
            publisherLock, languageLock;
        using (var reader = current.ExecuteReader())
        {
            if (!reader.Read() || (code is not null && reader.GetString(2) != code))
            {
                return null;
            }
            name = reader.GetString(0);
            seriesId = reader.GetString(1);
            title = reader.GetString(3);
            titleLock = reader.Bool(4);
            summary = reader.GetString(5);
            summaryLock = reader.Bool(6);
            numberLock = reader.Bool(7);
            numberSortLock = reader.Bool(8);
            numberImported = reader.Bool(9);
            releaseSet = !reader.IsDBNull(10);
            releaseLock = reader.Bool(11);
            authorsLock = reader.Bool(12);
            linksLock = reader.Bool(13);
            hasAuthors = reader.Bool(14);
            seriesTitle = reader.GetString(15);
            publisher = reader.GetString(16);
            publisherLock = reader.Bool(17);
            language = reader.GetString(18);
            languageLock = reader.Bool(19);
            // the file name's number orders the series (docs/file-names.md): it stays
            numberImported |= !reader.IsDBNull(20);
        }

        var now = session.Now();
        var filled = new List<string>();
        // what a PDF's document information filled counts as empty: a catalogue knows better (docs/architecture.md, "PDF metadata")
        var fromPdf = PdfMetadataSql.Get(session, bookId);
        var titleFromPdf = fromPdf?.Title is { } pdfTitle && title == pdfTitle;
        var newTitle = !titleLock && (title == name || (placeholderTitle is not null && title == placeholderTitle) || titleFromPdf) && !string.IsNullOrWhiteSpace(input.Title) && input.Title.Trim() != title ? input.Title.Trim() : null;
        if (newTitle is not null) filled.Add(IsbnLookupFields.Title);
        var summaryFromPdf = fromPdf?.Summary is { } pdfSummary && summary == pdfSummary;
        var newSummary = !summaryLock && (summary.Length == 0 || summaryFromPdf) && !string.IsNullOrWhiteSpace(input.Summary) && input.Summary.Trim() != summary ? input.Summary.Trim() : null;
        if (newSummary is not null) filled.Add(IsbnLookupFields.Summary);
        var newRelease = !releaseLock && !releaseSet ? input.ReleaseDate : null;
        if (newRelease is not null) filled.Add(IsbnLookupFields.ReleaseDate);
        string? newNumber = null;
        float? newNumberSort = null;
        if (!numberLock && !numberSortLock && !numberImported && input.Number is { } number && SameSeries(input.Series, seriesTitle)
            && float.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var sort) && float.IsFinite(sort))
        {
            newNumber = number;
            newNumberSort = sort;
            filled.Add(IsbnLookupFields.Number);
        }

        var update = session.Command("""
            UPDATE book_metadata SET
                title = COALESCE($title, title), title_key = COALESCE($titleKey, title_key),
                summary = COALESCE($summary, summary),
                release_date = COALESCE($release, release_date),
                number = COALESCE($number, number), number_sort = COALESCE($numberSort, number_sort),
                number_source = CASE WHEN $number IS NULL THEN number_source ELSE 1 END,
                last_modified_date = $now
            WHERE book_id = $b
            """);
        update.P("$title", newTitle).P("$titleKey", newTitle is null ? null : TextKey.Fold(newTitle)).P("$summary", newSummary).P("$release", newRelease)
            .P("$number", newNumber).P("$numberSort", newNumberSort).P("$now", now).P("$b", bookId);
        if (filled.Count > 0)
        {
            update.ExecuteNonQuery();
        }

        var authorsFromPdf = hasAuthors && PdfMetadataSql.AuthorsFromPdf(session, bookId, fromPdf);
        if (!authorsLock && (!hasAuthors || authorsFromPdf) && input.Authors.Count > 0)
        {
            MetadataWrites.ReplaceBookAuthors(session, bookId, input.Authors);
            filled.Add(IsbnLookupFields.Authors);
        }
        var replaced = new List<PdfMetadataSql.Field>();
        if (titleFromPdf && newTitle is not null) replaced.Add(PdfMetadataSql.Field.Title);
        if (summaryFromPdf && newSummary is not null) replaced.Add(PdfMetadataSql.Field.Summary);
        if (authorsFromPdf && filled.Contains(IsbnLookupFields.Authors)) replaced.Add(PdfMetadataSql.Field.Authors);
        PdfMetadataSql.Forget(session, bookId, replaced);
        if (!linksLock && input.Links.Count > 0 && AddLinks(session, bookId, input.Links))
        {
            filled.Add(IsbnLookupFields.Links);
        }

        var newPublisher = !publisherLock && publisher.Length == 0 && !string.IsNullOrWhiteSpace(input.Publisher) ? input.Publisher.Trim() : null;
        var newLanguage = !languageLock && language.Length == 0 && !string.IsNullOrWhiteSpace(input.Language) ? input.Language.Trim() : null;
        if (newPublisher is not null || newLanguage is not null)
        {
            var series = session.Command("""
                UPDATE series_metadata SET publisher = COALESCE($publisher, publisher), language = COALESCE($language, language), last_modified_date = $now
                WHERE series_id = $s
                """);
            series.P("$publisher", newPublisher).P("$language", newLanguage).P("$now", now).P("$s", seriesId);
            series.ExecuteNonQuery();
            var touchSeries = session.Command("UPDATE series SET last_modified_date = $now WHERE id = $s");
            touchSeries.P("$now", now).P("$s", seriesId);
            touchSeries.ExecuteNonQuery();
            Writes.IndexSeries(session, seriesId);
            Writes.Log(session, ChangeKind.Series, seriesId);
            if (newPublisher is not null) filled.Add(IsbnLookupFields.SeriesPublisher);
            if (newLanguage is not null) filled.Add(IsbnLookupFields.SeriesLanguage);
        }

        if (filled.Any(f => f is not IsbnLookupFields.SeriesPublisher and not IsbnLookupFields.SeriesLanguage))
        {
            var touch = session.Command("UPDATE book SET last_modified_date = $now WHERE id = $b");
            touch.P("$now", now).P("$b", bookId);
            touch.ExecuteNonQuery();
            Writes.Log(session, ChangeKind.Book, bookId);
            Writes.IndexBook(session, bookId);
            if (newNumber is not null)
            {
                // the numbering of the series follows (an imported number is kept)
                ScanRepository.SortBooks(session, seriesId);
            }
            MetadataWrites.RefreshSeriesAggregates(session, seriesId);
        }
        return filled;
    }

    /// <summary>
    /// The catalogue's series is the book's series: their folded titles are equal, or the catalogue's ends with the book's as whole
    /// words (catalogue "Die Legende der Drachenritter", folder "Drachenritter"; not "Die große Asterix-Comic-Kollektion", a
    /// collection that numbers its volumes on its own, and not "Thorgal" for "Die Welten von Thorgal", a spin-off); false without a
    /// series in the catalogue
    /// </summary>
    internal static bool SameSeries(string? catalogue, string series)
    {
        if (string.IsNullOrWhiteSpace(catalogue))
        {
            return false;
        }
        var a = TextKey.Fold(catalogue).Trim();
        var b = TextKey.Fold(series).Trim();
        return a == b || EndsWithWords(a, b);
    }

    private static bool EndsWithWords(string text, string end) =>
        end.Length >= 3 && text.Length > end.Length && text.EndsWith(end, StringComparison.Ordinal) && !char.IsLetterOrDigit(text[^(end.Length + 1)]);

    /// <summary>Appends the links whose URL the book does not have yet; true when one was added</summary>
    private static bool AddLinks(DbSession session, string bookId, IReadOnlyList<WebLink> links)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var position = 0;
        var select = session.Command("SELECT url, position FROM book_link WHERE book_id = $b");
        select.P("$b", bookId);
        using (var reader = select.ExecuteReader())
        {
            while (reader.Read())
            {
                existing.Add(reader.GetString(0));
                position = Math.Max(position, reader.GetInt32(1) + 1);
            }
        }
        var insert = session.Command("INSERT INTO book_link (book_id, position, label, url) VALUES ($b, $p, $l, $u)");
        var added = false;
        foreach (var link in links)
        {
            if (!existing.Add(link.Url))
            {
                continue;
            }
            insert.Parameters.Clear();
            insert.P("$b", bookId).P("$p", position++).P("$l", link.Label).P("$u", link.Url);
            insert.ExecuteNonQuery();
            added = true;
        }
        return added;
    }

    /// <summary>The book's last lookup: its ISBN, result, when, and the filled fields with their catalogues; null when never looked up</summary>
    public Task<BookLookupRecord?> GetBookLookupAsync(string bookId, CancellationToken cancellationToken) =>
        database.ReadAsync<BookLookupRecord?>(session =>
        {
            var command = session.Command("SELECT isbn, result, fields, looked_up_date FROM book_isbn_lookup WHERE book_id = $b");
            command.P("$b", bookId);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }
            var fields = reader.GetString(2).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(f => f.IndexOf(':') is var colon and > 0 ? (f[..colon], (string?)f[(colon + 1)..]) : (f, null))
                .Select(f => new FilledField(f.Item1, f.Item2 is null ? [] : f.Item2.Split('+', StringSplitOptions.RemoveEmptyEntries)))
                .ToList();
            return new BookLookupRecord(reader.GetString(0), reader.GetString(1), reader.Time(3), fields);
        }, cancellationToken);

    /// <summary>
    /// Records the lookup. The fields filled by earlier lookups of the same ISBN are kept (a retry or "Fill in by ISBN" that finds
    /// everything already there must not forget where those values came from); a new ISBN starts afresh.
    /// </summary>
    private static void Record(DbSession session, string bookId, string isbn, string result, string fields, DateTime now)
    {
        var previous = session.Command("SELECT fields FROM book_isbn_lookup WHERE book_id = $b AND isbn = $i");
        previous.P("$b", bookId).P("$i", isbn);
        if (previous.ExecuteScalar() is string earlier)
        {
            fields = MergeFields(earlier, fields);
        }
        var command = session.Command("""
            INSERT INTO book_isbn_lookup (book_id, isbn, result, fields, looked_up_date)
            SELECT id, $i, $r, $f, $now FROM book WHERE id = $b
            ON CONFLICT (book_id) DO UPDATE SET isbn = excluded.isbn, result = excluded.result, fields = excluded.fields, looked_up_date = excluded.looked_up_date
            """);
        command.P("$b", bookId).P("$i", isbn).P("$r", result).P("$f", fields).P("$now", now);
        command.ExecuteNonQuery();
    }

    /// <summary>"title:KB,authors:KB" + "summary:OPENLIBRARY" → "title:KB,authors:KB,summary:OPENLIBRARY" (a field filled now replaces its earlier entry)</summary>
    internal static string MergeFields(string earlier, string now)
    {
        static string Field(string entry) => entry.Split(':', 2)[0];
        var current = now.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var names = current.Select(Field).ToHashSet(StringComparer.Ordinal);
        return string.Join(',', earlier.Split(',', StringSplitOptions.RemoveEmptyEntries).Where(e => !names.Contains(Field(e))).Concat(current));
    }
}
