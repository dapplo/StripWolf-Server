using System.Text;
using StripWolf.Server.Client.Logic;
using StripWolf.Server.Domain;
using StripWolf.Server.Domain.Search;
using StripWolf.Server.Persistence.Repositories;

namespace StripWolf.Server.Tests.Data;

/// <summary>How a library's books are identified: the "Identified books" of the library statistics (GET admin/libraries/{id}/details)</summary>
public sealed class LibraryIdentificationTests
{
    private static CancellationToken Ct => TestDatabase.Ct;

    [Fact]
    public async Task Counts_each_book_once_by_its_isbn_or_issue_upc_and_where_it_came_from()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var series = await db.AddSeriesAsync(library, "Mixed", 2,
            "01 ComicInfo", "02 Barcode", "03 Ocr", "04 Matched", "05 Edited", "06 Upc", "07 Dutch code", "08 Nothing", "09 Ignored", "10 Original", "11 Converted");
        Assert.Equal(11, series.BooksAdded.Count);
        var all = await db.Database.ReadAsync(s =>
        {
            var command = s.Command("SELECT name, id FROM book");
            using var reader = command.ExecuteReader();
            var books = new Dictionary<string, string>(StringComparer.Ordinal);
            while (reader.Read())
            {
                books[reader.GetString(0)] = reader.GetString(1);
            }
            return books;
        }, Ct);

        await db.Database.WriteAsync(s =>
        {
            void Run(string sql, params (string Name, object Value)[] values)
            {
                var command = s.Command(sql);
                foreach (var (name, value) in values)
                {
                    command.Parameters.AddWithValue(name, value);
                }
                command.ExecuteNonQuery();
            }
            void Isbn(string book, string isbn, string source) =>
                Run("UPDATE book_metadata SET isbn = $i, isbn_source = $s WHERE book_id = $b", ("$i", isbn), ("$s", source), ("$b", all[book]));
            void Gtin(string book, string source, string gtin) =>
                Run("INSERT INTO book_gtin (book_id, source, gtin) VALUES ($b, $s, $g)", ("$b", all[book]), ("$s", source), ("$g", gtin));
            void Lookup(string book, string code, string result, string fields = "") =>
                Run("INSERT INTO book_isbn_lookup (book_id, isbn, result, fields, looked_up_date) VALUES ($b, $i, $r, $f, '2024-05-01T00:00:00.000Z')",
                    ("$b", all[book]), ("$i", code), ("$r", result), ("$f", fields));

            Isbn("01 ComicInfo", "9783551734018", "COMICINFO");
            Lookup("01 ComicInfo", "9783551734018", "APPLIED", "title:DNB");
            Isbn("02 Barcode", "9783551734025", "BARCODE");
            Lookup("02 Barcode", "9783551000000", "APPLIED", "title:DNB"); // the ISBN changed since: not looked up yet
            Isbn("03 Ocr", "9783987213724", "OCR");
            Run("INSERT INTO book_isbn (book_id, source, isbn, position) VALUES ($b, 'OCR', '9783987213724', 0), ($b, 'OCR', '9783987216589', 1)", ("$b", all["03 Ocr"]));
            Lookup("03 Ocr", "9783987213724", "NONE");
            Isbn("04 Matched", "9789050560146", "MATCHED");
            Lookup("04 Matched", "9789050560146", "FAILED");
            Isbn("05 Edited", "9782800100000", ""); // an ISBN of an older database without a source counts as edited
            // a US comic: its UPC with the issue add-on, read from the barcode and by OCR (the barcode one counts)
            Gtin("06 Upc", "OCR", "0759606095582+00111");
            Gtin("06 Upc", "BARCODE", "0759606095582+00111");
            Lookup("06 Upc", "0759606095582+00111", "PARTIAL", "title:METRON");
            Gtin("07 Dutch code", "BARCODE", "8712345678906+00123");
            Isbn("09 Ignored", "9783551734032", "BARCODE");
            Run("UPDATE book SET ignored_reason = 'TEXT_BOOK' WHERE id = $b", ("$b", all["09 Ignored"]));
            // a converted copy replaces its original: only the copy counts
            Isbn("10 Original", "9783551734049", "COMICINFO");
            Isbn("11 Converted", "9783551734049", "COMICINFO");
            Run("UPDATE book SET supersedes_book_id = $o WHERE id = $c", ("$o", all["10 Original"]), ("$c", all["11 Converted"]));
        }, Ct);

        var stats = await db.Libraries.DetailStatsAsync(library.Id, Ct);
        var identification = stats!.Identification!;

        Assert.Equal(9, identification.Books);
        Assert.Equal(7, identification.Identified);
        Assert.Equal(2, identification.Unidentified);
        Assert.Equal(1, identification.OtherCodes);
        Assert.Equal(1, identification.OtherIsbns);
        Assert.False(identification.LookupEnabled);
        Assert.Equal(
        [
            ("ISBN", "COMICINFO", 2L), ("ISBN", "BARCODE", 1L), ("ISBN", "OCR", 1L), ("ISBN", "MATCHED", 1L), ("ISBN", "USER", 1L),
            ("UPC", "COMICINFO", 0L), ("UPC", "BARCODE", 1L), ("UPC", "OCR", 0L),
        ], identification.Ways.Select(w => (w.Kind, w.Source, w.Count)));
        // found: ComicInfo and the UPC (partly); not found: OCR; failed: matched; not yet: barcode (changed), edited, converted
        Assert.Equal([("FOUND", 2L), ("NOT_FOUND", 1L), ("FAILED", 1L), ("NOT_YET", 3L)], identification.Lookups.Select(l => (l.Name, l.Count)));

        // the "Not identified" filter of "Find books", which the statistics link to, lists exactly the books counted here
        async Task<string[]> Find(string identified)
        {
            var body = BookSearchQuery.Empty.With(("library", library.Id), ("identified", identified)).ToJson();
            var search = SearchRequestParser.Parse(Encoding.UTF8.GetBytes(body), SearchTarget.Book);
            var page = await db.Books.SearchAsync(search, "u", LibraryAccess.All, PageRequest.Of(0, 20), Ct);
            return [.. page.Content.Select(book => book.Name).Order(StringComparer.Ordinal)];
        }
        Assert.Equal(["07 Dutch code", "08 Nothing"], await Find("no"));
        Assert.Equal(["01 ComicInfo", "02 Barcode", "03 Ocr", "04 Matched", "05 Edited", "06 Upc", "11 Converted"], await Find("yes"));
    }

    [Fact]
    public async Task Counts_from_the_librarys_books_without_planner_statistics()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        await db.AddSeriesAsync(library, "Alpha", 1, "Alpha 1", "Alpha 2");
        await db.Database.WriteAsync(s => s.Exec("DELETE FROM sqlite_stat1"), Ct);

        var plan = await db.Database.ReadAsync(session =>
        {
            using var command = LibraryRepository.DetailIdentificationCommand(session, library.Id);
            command.CommandText = "EXPLAIN QUERY PLAN " + command.CommandText;
            using var reader = command.ExecuteReader();
            var lines = new List<string>();
            while (reader.Read())
            {
                lines.Add(reader.GetString(3));
            }
            return lines;
        }, Ct);
        Assert.Contains(plan, line => line.Contains("SEARCH b USING INDEX ux_book_library_url (library_id=?)", StringComparison.Ordinal));
        Assert.DoesNotContain(plan, line => line.StartsWith("SCAN", StringComparison.Ordinal));
    }
}
