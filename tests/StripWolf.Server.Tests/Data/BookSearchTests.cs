using System.Text;
using StripWolf.Server.Domain;
using StripWolf.Server.Domain.Search;
using StripWolf.Server.Persistence.Repositories;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Tests.Data;

/// <summary>The StripWolf book conditions of the advanced book search (docs/book-search.md)</summary>
public sealed class BookSearchTests
{
    private static CancellationToken Ct => TestDatabase.Ct;

    private static readonly DateTime FileTime = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static SearchRequest Book(string json) => SearchRequestParser.Parse(Encoding.UTF8.GetBytes(json), SearchTarget.Book);

    private static async Task<List<string>> NamesAsync(TestDatabase db, string condition)
    {
        var page = await db.Books.SearchAsync(Book("{\"condition\":" + condition + "}"), "u", LibraryAccess.All, PageRequest.Of(0, 100), Ct);
        return page.Content.Select(b => b.Name).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Four books: "Tintin 01 Kuifje" (ComicInfo, manga, ISBN from ComicInfo, Hergé, 3 large pages, a double page, solid RAR),
    /// "Asterix 02" (black and white, ISBN from the barcode, 2 small pages, PDF), "Ölfass 03" (no ComicInfo, no ISBN, barcode NONE)
    /// and "Zorro 04" (no ComicInfo, no ISBN, never scanned, the default 10 pages of 300 x 450)
    /// </summary>
    private static async Task<(TestDatabase Db, List<string> Ids)> SeedAsync()
    {
        var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var result = await db.AddSeriesAsync(library, "Mixed", 10, "Tintin 01 Kuifje", "Asterix 02", "Ölfass 03", "Zorro 04");
        var ids = result.BooksAdded.ToList();

        await db.Scan.SaveAnalysisAsync(ids[0], new MediaAnalysis("READY", "application/x-rar-compressed; version=5", "",
        [
            new MediaPageInput("a.jpg", "image/jpeg", 1600, 2400, 10),
            new MediaPageInput("b.jpg", "image/jpeg", 3200, 2400, 10, DoublePage: true),
            new MediaPageInput("c.jpg", "image/jpeg", 1600, 2400, 10),
        ], Solid: true), Ct);
        await db.Scan.SaveComicInfoAsync(ids[0], new ComicInfoInput { Manga = "YesAndRightToLeft", BlackAndWhite = "No" }, Ct);
        await db.Scan.ApplyBookMetadataAsync(ids[0], new BookMetadataInput
        {
            Isbn = "9782203001015",
            Authors = [new Author("Hergé", "writer"), new Author("Bob de Moor", "penciller")],
        }, Ct);

        await db.Scan.SaveAnalysisAsync(ids[1], new MediaAnalysis("READY", "application/pdf", "",
        [
            new MediaPageInput("1", "image/jpeg", 600, 900, 10),
            new MediaPageInput("2", "image/jpeg", 600, 800, 10),
        ]), Ct);
        await db.Scan.SaveComicInfoAsync(ids[1], new ComicInfoInput { BlackAndWhite = "Yes", Manga = "No" }, Ct);
        var barcodes = new BarcodeRepository(db.Database);
        Assert.True(await barcodes.SaveAsync(ids[1], 1000 + "Asterix 02".Length, FileTime, 1, "FOUND", "9783770400010", 2, "9783770400010", cancellationToken: Ct));
        await barcodes.SaveAsync(ids[2], 1000 + "Ölfass 03".Length, FileTime, 1, "NONE", null, 10, null, cancellationToken: Ct);
        return (db, ids);
    }

    [Fact]
    public async Task Isbn_conditions_find_books_without_isbn_and_by_source()
    {
        var (db, _) = await SeedAsync();
        await using (db)
        {
            Assert.Equal(["Zorro 04", "Ölfass 03"], await NamesAsync(db, """{"isbn":{"operator":"isNull"}}"""));
            Assert.Equal(["Asterix 02", "Tintin 01 Kuifje"], await NamesAsync(db, """{"isbn":{"operator":"isNotNull"}}"""));
            Assert.Equal(["Tintin 01 Kuifje"], await NamesAsync(db, """{"isbn":{"operator":"beginsWith","value":"978-2"}}"""));
            Assert.Equal(["Asterix 02"], await NamesAsync(db, """{"isbn":{"operator":"is","value":"978-3-7704-0001-0"}}"""));
            Assert.Equal(["Tintin 01 Kuifje"], await NamesAsync(db, """{"isbnSource":{"operator":"is","value":"comicinfo"}}"""));
            Assert.Equal(["Asterix 02"], await NamesAsync(db, """{"isbnSource":{"operator":"is","value":"BARCODE"}}"""));
            Assert.Equal(["Tintin 01 Kuifje", "Zorro 04", "Ölfass 03"], await NamesAsync(db, """{"isbnSource":{"operator":"isNot","value":"BARCODE"}}"""));
            // the barcode search: found, found nothing, never ran
            Assert.Equal(["Asterix 02"], await NamesAsync(db, """{"barcode":{"operator":"is","value":"FOUND"}}"""));
            Assert.Equal(["Ölfass 03"], await NamesAsync(db, """{"barcode":{"operator":"is","value":"NONE"}}"""));
            Assert.Equal(["Tintin 01 Kuifje", "Zorro 04"], await NamesAsync(db, """{"barcode":{"operator":"is","value":"NOT_SCANNED"}}"""));
            Assert.Equal(["Asterix 02", "Ölfass 03"], await NamesAsync(db, """{"barcode":{"operator":"isNot","value":"NOT_SCANNED"}}"""));
        }
    }

    [Fact]
    public async Task Upc_condition_finds_north_american_issue_upcs_only()
    {
        var (db, ids) = await SeedAsync();
        await using (db)
        {
            await db.Database.WriteAsync(session =>
            {
                // Ölfass: a US comic's UPC with its issue add-on; Zorro: a Dutch product code with an add-on (no comic database knows it)
                foreach (var (id, gtin) in new[] { (ids[2], "0759606095582+00111"), (ids[3], "8712345678906+00123") })
                {
                    var command = session.Command("INSERT INTO book_gtin (book_id, source, gtin) VALUES ($b, 'BARCODE', $g)");
                    command.Parameters.AddWithValue("$b", id);
                    command.Parameters.AddWithValue("$g", gtin);
                    command.ExecuteNonQuery();
                }
            }, Ct);
            Assert.Equal(["Ölfass 03"], await NamesAsync(db, """{"upc":{"operator":"isNotNull"}}"""));
            Assert.Equal(["Asterix 02", "Tintin 01 Kuifje", "Zorro 04"], await NamesAsync(db, """{"upc":{"operator":"isNull"}}"""));
            // digits only: the add-on may be written with a space or without
            Assert.Equal(["Ölfass 03"], await NamesAsync(db, """{"upc":{"operator":"is","value":"0759606095582 00111"}}"""));
            Assert.Equal(["Ölfass 03"], await NamesAsync(db, """{"upc":{"operator":"contains","value":"75960609558200111"}}"""));
            Assert.Equal(["Asterix 02", "Tintin 01 Kuifje", "Zorro 04"], await NamesAsync(db, """{"upc":{"operator":"doesNotContain","value":"759606"}}"""));
        }
    }

    [Fact]
    public async Task Found_barcode_is_given_with_its_page()
    {
        var (db, ids) = await SeedAsync();
        await using (db)
        {
            var barcodes = new BarcodeRepository(db.Database);
            Assert.Equal(("9783770400010", 2), await barcodes.GetFoundAsync(ids[1], Ct));
            Assert.Null(await barcodes.GetFoundAsync(ids[2], Ct)); // searched, nothing found
            Assert.Null(await barcodes.GetFoundAsync(ids[0], Ct)); // never searched
        }
    }

    [Fact]
    public async Task IsbnLookup_condition_splits_books_by_their_last_catalogue_lookup()
    {
        var (db, ids) = await SeedAsync();
        await using (db)
        {
            await db.Database.WriteAsync(session =>
            {
                // Tintin: filled a title (and links); Asterix: a catalogue knew it, only links were new; Ölfass: no catalogue knew it;
                // Zorro: never looked up
                foreach (var (id, result, fields) in new[]
                {
                    (ids[0], "PARTIAL", "links:BNF,title:BNF+OPENLIBRARY"),
                    (ids[1], "APPLIED", "links:DNB"),
                    (ids[2], "NONE", ""),
                })
                {
                    var command = session.Command("""
                        INSERT INTO book_isbn_lookup (book_id, isbn, result, fields, looked_up_date) VALUES ($b, '9780000000002', $r, $f, '2026-12-15T00:00:00Z')
                        """);
                    command.Parameters.AddWithValue("$b", id);
                    command.Parameters.AddWithValue("$r", result);
                    command.Parameters.AddWithValue("$f", fields);
                    command.ExecuteNonQuery();
                }
            }, Ct);
            Assert.Equal(["Tintin 01 Kuifje"], await NamesAsync(db, """{"isbnLookup":{"operator":"is","value":"FILLED"}}"""));
            Assert.Equal(["Asterix 02"], await NamesAsync(db, """{"isbnLookup":{"operator":"is","value":"nothing_filled"}}"""));
            Assert.Equal(["Ölfass 03"], await NamesAsync(db, """{"isbnLookup":{"operator":"is","value":"NONE"}}"""));
            Assert.Empty(await NamesAsync(db, """{"isbnLookup":{"operator":"is","value":"FAILED"}}"""));
            Assert.Equal(["Zorro 04"], await NamesAsync(db, """{"isbnLookup":{"operator":"is","value":"NOT_LOOKED_UP"}}"""));
            Assert.Equal(["Asterix 02", "Zorro 04", "Ölfass 03"], await NamesAsync(db, """{"isbnLookup":{"operator":"isNot","value":"FILLED"}}"""));
        }
    }

    [Fact]
    public async Task File_name_path_and_author_name_match_without_case_and_accents()
    {
        var (db, _) = await SeedAsync();
        await using (db)
        {
            Assert.Equal(["Tintin 01 Kuifje"], await NamesAsync(db, """{"fileName":{"operator":"contains","value":"KUIFJE"}}"""));
            Assert.Equal(["Ölfass 03"], await NamesAsync(db, """{"fileName":{"operator":"beginsWith","value":"olfass"}}"""));
            Assert.Equal(["Zorro 04"], await NamesAsync(db, """{"fileName":{"operator":"is","value":"zorro 04.cbz"}}"""));
            Assert.Equal(["Asterix 02", "Tintin 01 Kuifje", "Zorro 04", "Ölfass 03"], await NamesAsync(db, """{"fileName":{"operator":"endsWith","value":".CBZ"}}"""));
            // the folder is part of the path, not of the file name
            Assert.Empty(await NamesAsync(db, """{"fileName":{"operator":"contains","value":"mixed"}}"""));
            Assert.Equal(4, (await NamesAsync(db, """{"filePath":{"operator":"contains","value":"/MIXED/"}}""")).Count);
            Assert.Equal(["Tintin 01 Kuifje"], await NamesAsync(db, """{"authorName":{"operator":"contains","value":"herge"}}"""));
            Assert.Equal(["Tintin 01 Kuifje"], await NamesAsync(db, """{"authorName":{"operator":"is","value":"bob DE moor"}}"""));
            // negated: books where no author matches (books without authors too)
            Assert.Equal(["Asterix 02", "Zorro 04", "Ölfass 03"], await NamesAsync(db, """{"authorName":{"operator":"doesNotContain","value":"Herg"}}"""));
        }
    }

    [Fact]
    public async Task Flags_and_comicinfo_conditions()
    {
        var (db, _) = await SeedAsync();
        await using (db)
        {
            Assert.Equal(["Asterix 02", "Tintin 01 Kuifje"], await NamesAsync(db, """{"comicInfo":{"operator":"isTrue"}}"""));
            Assert.Equal(["Zorro 04", "Ölfass 03"], await NamesAsync(db, """{"comicInfo":{"operator":"isFalse"}}"""));
            Assert.Equal(["Tintin 01 Kuifje"], await NamesAsync(db, """{"manga":{"operator":"isTrue"}}"""));
            Assert.Equal(["Asterix 02", "Zorro 04", "Ölfass 03"], await NamesAsync(db, """{"manga":{"operator":"isFalse"}}"""));
            Assert.Equal(["Asterix 02"], await NamesAsync(db, """{"blackAndWhite":{"operator":"isTrue"}}"""));
            Assert.Equal(["Tintin 01 Kuifje"], await NamesAsync(db, """{"solid":{"operator":"isTrue"}}"""));
            Assert.Equal(["Tintin 01 Kuifje"], await NamesAsync(db, """{"doublePage":{"operator":"isTrue"}}"""));
            Assert.Equal(3, (await NamesAsync(db, """{"doublePage":{"operator":"isFalse"}}""")).Count);
            Assert.Empty(await NamesAsync(db, """{"converted":{"operator":"isTrue"}}"""));
            Assert.Empty(await NamesAsync(db, """{"originalReplaced":{"operator":"isTrue"}}"""));
            Assert.Empty(await NamesAsync(db, """{"uploaded":{"operator":"isTrue"}}"""));
            Assert.Equal(4, (await NamesAsync(db, """{"uploaded":{"operator":"isFalse"}}""")).Count);
        }
    }

    [Fact]
    public async Task Page_count_resolution_size_and_format_conditions()
    {
        var (db, _) = await SeedAsync();
        await using (db)
        {
            // greaterThan / lessThan include the value, as Komga's numeric conditions
            Assert.Equal(["Tintin 01 Kuifje", "Zorro 04", "Ölfass 03"], await NamesAsync(db, """{"pageCount":{"operator":"greaterThan","value":3}}"""));
            Assert.Equal(["Asterix 02"], await NamesAsync(db, """{"pageCount":{"operator":"lessThan","value":2}}"""));
            Assert.Equal(["Asterix 02"], await NamesAsync(db, """{"pageCount":{"operator":"is","value":2}}"""));
            // the largest page counts
            Assert.Equal(["Tintin 01 Kuifje"], await NamesAsync(db, """{"pageHeight":{"operator":"greaterThan","value":2000}}"""));
            Assert.Equal(["Tintin 01 Kuifje"], await NamesAsync(db, """{"pageWidth":{"operator":"is","value":3200}}"""));
            Assert.Equal(["Zorro 04", "Ölfass 03"], await NamesAsync(db, """{"pageHeight":{"operator":"lessThan","value":450}}"""));
            Assert.Equal(["Asterix 02", "Zorro 04", "Ölfass 03"], await NamesAsync(db, """{"pageWidth":{"operator":"lessThan","value":1000}}"""));
            Assert.Equal(["Asterix 02"], await NamesAsync(db, """{"fileSize":{"operator":"is","value":1010}}"""));
            Assert.Equal(["Tintin 01 Kuifje"], await NamesAsync(db, """{"fileSize":{"operator":"greaterThan","value":1015}}"""));
            Assert.Equal(["Tintin 01 Kuifje"], await NamesAsync(db, """{"fileFormat":{"operator":"is","value":"cbr"}}"""));
            Assert.Equal(["Asterix 02"], await NamesAsync(db, """{"fileFormat":{"operator":"is","value":"PDF"}}"""));
            Assert.Equal(["Zorro 04", "Ölfass 03"], await NamesAsync(db, """{"fileFormat":{"operator":"is","value":"CBZ"}}"""));
            Assert.Equal(["Asterix 02", "Tintin 01 Kuifje"], await NamesAsync(db, """{"fileFormat":{"operator":"isNot","value":"CBZ"}}"""));
            // combined: comic archives without an ISBN whose barcode search found nothing
            Assert.Equal(["Ölfass 03"], await NamesAsync(db,
                """{"allOf":[{"isbn":{"operator":"isNull"}},{"fileFormat":{"operator":"isNot","value":"PDF"}},{"barcode":{"operator":"is","value":"NONE"}}]}"""));
        }
    }

    [Fact]
    public async Task Added_condition_goes_by_the_date_a_book_was_added()
    {
        var (db, ids) = await SeedAsync();
        await using (db)
        {
            // the clock stands at 2024-05-17 12:00 UTC
            await db.Database.WriteAsync(session =>
            {
                foreach (var (id, added) in new[]
                {
                    (ids[0], "2024-05-16T22:00:00.000Z"),
                    (ids[1], "2024-05-16T21:59:59.999Z"),
                    (ids[2], "2024-05-10T12:00:00.000Z"),
                    (ids[3], "2023-01-01T00:00:00.000Z"),
                })
                {
                    // a later change does not make a book newly added
                    session.Command("UPDATE book SET created_date = $d, last_modified_date = '2024-05-17T11:00:00.000Z' WHERE id = $b")
                        .P("$d", added).P("$b", id).ExecuteNonQuery();
                }
            }, Ct);
            // after includes the moment itself and before does not: a day (here in Berlin) has no gap and no overlap
            Assert.Equal(["Tintin 01 Kuifje"], await NamesAsync(db, """{"createdDate":{"operator":"after","dateTime":"2024-05-17T00:00:00+02:00"}}"""));
            Assert.Equal(["Asterix 02", "Zorro 04", "Ölfass 03"], await NamesAsync(db, """{"createdDate":{"operator":"before","dateTime":"2024-05-16T22:00:00Z"}}"""));
            Assert.Equal(["Asterix 02"], await NamesAsync(db,
                """{"allOf":[{"createdDate":{"operator":"after","dateTime":"2024-05-15T22:00:00Z"}},{"createdDate":{"operator":"before","dateTime":"2024-05-16T22:00:00Z"}}]}"""));
            Assert.Equal(["Asterix 02", "Tintin 01 Kuifje", "Ölfass 03"], await NamesAsync(db, """{"createdDate":{"operator":"isInTheLast","duration":"P7D"}}"""));
            Assert.Equal(["Zorro 04"], await NamesAsync(db, """{"createdDate":{"operator":"isNotInTheLast","duration":"P7D"}}"""));
            // longer than the calendar: everything
            Assert.Equal(4, (await NamesAsync(db, """{"createdDate":{"operator":"isInTheLast","duration":"P3000000D"}}""")).Count);
        }
    }

    [Fact]
    public async Task Publisher_and_language_of_the_series_filter_books()
    {
        var (db, ids) = await SeedAsync();
        await using (db)
        {
            var seriesId = (await db.Books.GetAsync(ids[0], "u", LibraryAccess.All, Ct))!.SeriesId;
            await db.Scan.ApplySeriesMetadataAsync(seriesId, new SeriesMetadataInput { Publisher = "Casterman", Language = "fr" }, Ct);
            Assert.Equal(4, (await NamesAsync(db, """{"publisher":{"operator":"is","value":"casterman"}}""")).Count);
            Assert.Empty(await NamesAsync(db, """{"publisher":{"operator":"isNot","value":"Casterman"}}"""));
            Assert.Equal(4, (await NamesAsync(db, """{"language":{"operator":"is","value":"FR"}}""")).Count);
        }
    }

    [Fact]
    public async Task A_books_own_publisher_wins_over_its_series()
    {
        var (db, ids) = await SeedAsync();
        await using (db)
        {
            var seriesId = (await db.Books.GetAsync(ids[0], "u", LibraryAccess.All, Ct))!.SeriesId;
            await db.Scan.ApplySeriesMetadataAsync(seriesId, new SeriesMetadataInput { Publisher = "Casterman" }, Ct);
            await db.Scan.ApplyBookMetadataAsync(ids[1], new BookMetadataInput { Publisher = "Gl\u00e9nat" }, Ct);
            await db.Scan.ApplyBookMetadataAsync(ids[2], new BookMetadataInput { Publisher = "Glenat" }, Ct);

            // case and accents do not matter, and the list names such spellings once
            Assert.Equal(["Asterix 02", "\u00d6lfass 03"], await NamesAsync(db, """{"publisher":{"operator":"is","value":"GLENAT"}}"""));
            Assert.Equal(["Tintin 01 Kuifje", "Zorro 04"], await NamesAsync(db, """{"publisher":{"operator":"is","value":"Casterman"}}"""));
            Assert.Equal(["Tintin 01 Kuifje", "Zorro 04"], await NamesAsync(db, """{"publisher":{"operator":"isNot","value":"Glenat"}}"""));
            var publishers = await db.Referential.BookPublishersAsync(ReferentialScope.None, LibraryAccess.All, Ct);
            Assert.Equal(2, publishers.Count);
            Assert.Equal("Casterman", publishers[0]);

            // a person's edit of the series wins over what a file or catalogue said about a book, but not over an edited book
            await db.Metadata.PatchBookAsync(ids[1], new BookMetadataUpdate { Publisher = "Dargaud", PublisherLock = true }, LibraryAccess.All, Ct);
            await db.Metadata.PatchSeriesAsync(seriesId, new SeriesMetadataUpdate { Publisher = "Standaard", PublisherLock = true }, LibraryAccess.All, Ct);
            Assert.Equal(["Asterix 02"], await NamesAsync(db, """{"publisher":{"operator":"is","value":"Dargaud"}}"""));
            Assert.Equal(3, (await NamesAsync(db, """{"publisher":{"operator":"is","value":"Standaard"}}""")).Count);

            // a locked publisher is not replaced by the file's; cleared, the series' applies again
            await db.Scan.ApplyBookMetadataAsync(ids[1], new BookMetadataInput { Publisher = "Other" }, Ct);
            Assert.Equal("Dargaud", (await db.Books.GetAsync(ids[1], "u", LibraryAccess.All, Ct))!.Metadata.Publisher);
            await db.Metadata.PatchBookAsync(ids[1], new BookMetadataUpdate { Publisher = new Optional<string?>(null) }, LibraryAccess.All, Ct);
            Assert.Equal(4, (await NamesAsync(db, """{"publisher":{"operator":"is","value":"Standaard"}}""")).Count);
        }
    }

    [Fact]
    public async Task Sorting_and_paging_work_with_the_new_conditions()
    {
        var (db, _) = await SeedAsync();
        await using (db)
        {
            var page = await db.Books.SearchAsync(Book("""{"condition":{"isbn":{"operator":"isNull"}}}"""), "u", LibraryAccess.All,
                PageRequest.Of(0, 1).WithSort(SortOrder.Desc("name")), Ct);
            Assert.Equal(2, page.TotalElements);
            Assert.Equal("Ölfass 03", Assert.Single(page.Content).Name);
        }
    }

    [Theory]
    [InlineData("""{"condition":{"isbnSource":{"operator":"is","value":"SCANNER"}}}""")]
    [InlineData("""{"condition":{"barcode":{"operator":"isNull"}}}""")]
    [InlineData("""{"condition":{"fileFormat":{"operator":"is","value":"DOCX"}}}""")]
    [InlineData("""{"condition":{"pageCount":{"operator":"greaterThan","value":1.5}}}""")]
    [InlineData("""{"condition":{"pageCount":{"operator":"greaterThan","value":-1}}}""")]
    [InlineData("""{"condition":{"pageCount":{"operator":"isNull"}}}""")]
    [InlineData("""{"condition":{"createdDate":{"operator":"isNull"}}}""")]
    [InlineData("""{"condition":{"createdDate":{"operator":"after","dateTime":"yesterday"}}}""")]
    [InlineData("""{"condition":{"fileName":{"operator":"isNull"}}}""")]
    [InlineData("""{"condition":{"comicInfo":{"operator":"is","value":"true"}}}""")]
    public void Invalid_conditions_are_refused(string json)
    {
        Assert.Throws<SearchRequestException>(() => Book(json));
    }

    [Theory]
    [InlineData("isbn")]
    [InlineData("fileName")]
    [InlineData("comicInfo")]
    [InlineData("pageCount")]
    [InlineData("createdDate")]
    public void New_conditions_are_books_only(string field)
    {
        var json = "{\"condition\":{\"" + field + "\":{\"operator\":\"isTrue\"}}}";
        var e = Assert.Throws<SearchRequestException>(() => SearchRequestParser.Parse(Encoding.UTF8.GetBytes(json), SearchTarget.Series));
        Assert.Contains("not supported for series", e.Message);
    }
}
