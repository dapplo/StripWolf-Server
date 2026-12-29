using StripWolf.Server.Domain;
using System.Diagnostics;
using StripWolf.Server.Domain.Search;
using StripWolf.Server.Persistence.Repositories;
using StripWolf.Server.Persistence.Sql;
using StripWolf.Server.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using StripWolf.Server.Application.LooseBooks;

namespace StripWolf.Server.Tests.Data;

/// <summary>
/// Speed on a large library: 5,000 series with 10 books each (50,000 books), 10 pages per book, one user who touched 2,000 series.
/// The data is seeded with set-based SQL (the scanner path is covered elsewhere). Bounds are generous so slow CI machines pass; the
/// measured times are written to the test output.
/// </summary>
public sealed class PerformanceTests(ITestOutputHelper output)
{
    private const int SeriesCount = 5_000;
    private const int BooksPerSeries = 10;
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(2);
    private static CancellationToken Ct => TestDatabase.Ct;

    /// <summary>What the browser's series list asks for a letter (SearchBody.TitleLetter)</summary>
    private static SearchRequest ByLetter(string libraryId, string? letter)
    {
        var json = new StripWolf.Server.Client.Services.SearchBody().WithoutTrash().Is("libraryId", libraryId).TitleLetter(letter).ToJson();
        return StripWolf.Server.Web.Search.SearchRequestParser.Parse(System.Text.Encoding.UTF8.GetBytes(json), SearchTarget.Series);
    }

    private static PageRequest SeriesPage(int page) => PageRequest.Of(page, 60, SortOrder.Asc("metadata.titleSort"));

    [Fact]
    public async Task Large_library_queries_are_fast()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var user = await db.AddUserAsync();
        var seed = Stopwatch.StartNew();
        await db.Database.WriteAsync(s => Seed(s, library.Id, user.Id), Ct);
        await db.Database.OptimizeAsync(Ct);
        output.WriteLine($"seeded in {seed.ElapsedMilliseconds} ms");

        var all = LibraryAccess.All;
        var restricted = LibraryAccess.Only([library.Id], new ContentRestrictions(12, false, [], ["mature"]));

        async Task<T> Timed<T>(string name, Func<Task<T>> query)
        {
            await query(); // warm the statement and page caches
            var watch = Stopwatch.StartNew();
            var result = await query();
            watch.Stop();
            output.WriteLine($"{name}: {watch.Elapsed.TotalMilliseconds:F1} ms");
            Assert.True(watch.Elapsed < Bound, $"{name} took {watch.Elapsed.TotalMilliseconds} ms");
            return result;
        }

        var first = await Timed("series page 0 by title", () => db.Series.SearchAsync(SearchRequest.Empty, user.Id, all, PageRequest.Of(0, 20, SortOrder.Asc("metadata.titleSort")), Ct));
        Assert.Equal(SeriesCount, first.TotalElements);
        Assert.Equal(20, first.Content.Count);
        Assert.Equal(BooksPerSeries, first.Content[0].BooksCount);

        var deep = await Timed("series last page, restricted", () => db.Series.SearchAsync(SearchRequest.Empty, user.Id, restricted, PageRequest.Of(100, 20, SortOrder.Desc("createdDate")), Ct));
        Assert.NotEmpty(deep.Content);

        var filtered = await Timed("series complex filter", () => db.Series.SearchAsync(new SearchRequest(new AllOfCondition([
            new StringCondition(SearchField.Genre, SearchOperator.Is, "Genre 3"),
            new AnyOfCondition([new StringCondition(SearchField.Language, SearchOperator.Is, "de"), new NumericCondition(SearchField.AgeRating, SearchOperator.LessThan, 6)]),
            new StringCondition(SearchField.ReadStatus, SearchOperator.IsNot, "READ"),
            new StringCondition(SearchField.Title, SearchOperator.Contains, "9"),
        ]), null), user.Id, all, PageRequest.Of(0, 50, SortOrder.Asc("metadata.titleSort")), Ct));
        Assert.NotEmpty(filtered.Content);

        var fts = await Timed("series full text", () => db.Series.SearchAsync(new SearchRequest(null, "series 42"), user.Id, all, PageRequest.Of(0, 20), Ct));
        Assert.NotEmpty(fts.Content);
        var bookFts = await Timed("book full text", () => db.Books.SearchAsync(new SearchRequest(null, "series 4"), user.Id, all, PageRequest.Of(0, 20), Ct));
        Assert.NotEmpty(bookFts.Content);

        // the letters above a series list, each a filter: every series, none, and none of A to Z, plus the counts that enable them
        foreach (var (letter, found) in new[] { ("S", SeriesCount), ("U", 0), ("#", 0) })
        {
            var series = await Timed($"series with letter {letter}", () => db.Series.SearchAsync(ByLetter(library.Id, letter), user.Id, restricted, SeriesPage(0), Ct));
            Assert.Equal(found == 0, series.TotalElements == 0);
        }
        await Timed("series per letter", () => db.Series.AlphabeticalGroupsAsync(ByLetter(library.Id, null), user.Id, restricted, Ct));

        // the advanced book search (docs/book-search.md): conditions that scan every book, a page subquery per book, a large sort
        var noIsbn = await Timed("book search: no ISBN, file name, largest page, by size", () => db.Books.SearchAsync(new SearchRequest(new AllOfCondition([
            new BooleanCondition(SearchField.Deleted, false),
            new StringCondition(SearchField.Isbn, SearchOperator.IsNull, null),
            new StringCondition(SearchField.FileName, SearchOperator.Contains, "7.CBZ"),
            new NumericCondition(SearchField.PageHeight, SearchOperator.GreaterThan, 1200),
            new BooleanCondition(SearchField.ComicInfo, false),
        ]), null), user.Id, all, PageRequest.Of(3, 50, SortOrder.Desc("fileSize")), Ct));
        Assert.Equal(SeriesCount, noIsbn.TotalElements);
        var byAuthor = await Timed("book search: author contains", () => db.Books.SearchAsync(new SearchRequest(
            new StringCondition(SearchField.AuthorName, SearchOperator.Contains, "thor 29"), null), user.Id, all, PageRequest.Of(0, 50, SortOrder.Asc("name")), Ct));
        Assert.NotEmpty(byAuthor.Content);

        var addedRange = await Timed("book search: added in a range, newest first", () => db.Books.SearchAsync(new SearchRequest(new AllOfCondition([
            new BooleanCondition(SearchField.Deleted, false),
            new DateCondition(SearchField.CreatedDate, SearchOperator.After, new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero), null),
            new DateCondition(SearchField.CreatedDate, SearchOperator.Before, new DateTimeOffset(2100, 1, 1, 0, 0, 0, TimeSpan.Zero), null),
        ]), null), user.Id, all, PageRequest.Of(3, 50, SortOrder.Desc("createdDate")), Ct));
        Assert.Equal(50, addedRange.Content.Count);

        var books = await Timed("books page sorted by release", () => db.Books.SearchAsync(new SearchRequest(new AuthorCondition(SearchOperator.Is, "Author 7", null), null),
            user.Id, all, PageRequest.Of(2, 50, SortOrder.Desc("metadata.releaseDate")), Ct));
        Assert.Equal(50, books.Content.Count);
        Assert.Equal(167, books.TotalElements);

        var ofSeries = await Timed("books of a series", () => db.Books.OfSeriesAsync("S000000002500", null, user.Id, all, PageRequest.Of(0, 100), Ct));
        Assert.Equal(BooksPerSeries, ofSeries.Content.Count);

        var seriesRows = await Timed("series book rows (series page)", () => db.Books.SeriesRowsAsync("S000000002500", user.Id, all, Ct));
        Assert.Equal(ofSeries.Content.Select(b => b.Id), seriesRows!.Books.Select(b => b.Id));
        // the series page's query reads the series' books through ix_book_series and everything else by key: no table scan
        foreach (var access in new[] { all, restricted })
        {
            var plan = await db.Database.ReadAsync(session =>
            {
                using var command = BookRepository.SeriesRowsCommand(session, "S000000002500", user.Id, access);
                command.CommandText = "EXPLAIN QUERY PLAN " + command.CommandText;
                var details = new List<string>();
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    details.Add(reader.GetString(3));
                }
                return details;
            }, Ct);
            output.WriteLine(string.Join("\n", plan));
            Assert.Contains(plan, line => line.Contains("SEARCH b USING INDEX ix_book_series", StringComparison.Ordinal));
            Assert.DoesNotContain(plan, line => line.StartsWith("SCAN ", StringComparison.Ordinal) && !line.Contains("json_each", StringComparison.Ordinal));
        }

        // the library totals of the library cards: one pass over the books, the rest by key
        var stats = await Timed("library stats", () => db.Libraries.StatsAsync(user.Id, all, true, Ct));
        Assert.Equal((SeriesCount, SeriesCount * BooksPerSeries, SeriesCount * BooksPerSeries * 10L, 2000, 200),
            (stats[0].SeriesCount, stats[0].BooksCount, stats[0].PagesCount, stats[0].BooksReadCount, stats[0].BooksInProgressCount));
        Assert.Equal(SeriesCount * (BooksPerSeries * 1_000_000L + 55), stats[0].FileSize);
        var restrictedStats = await Timed("library stats, restricted", () => db.Libraries.StatsAsync(user.Id, restricted, false, Ct));
        Assert.True(restrictedStats[0].BooksCount < stats[0].BooksCount);
        foreach (var access in new[] { all, restricted })
        {
            var plan = await db.Database.ReadAsync(session =>
            {
                using var command = LibraryRepository.StatsCommand(session, user.Id, access);
                command.CommandText = "EXPLAIN QUERY PLAN " + command.CommandText;
                var details = new List<string>();
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    details.Add(reader.GetString(3));
                }
                return details;
            }, Ct);
            output.WriteLine(string.Join("\n", plan));
            // one pass over the books (driven by book or by series_metadata), every other table by key
            // (a caller limited to libraries may be driven by the book's library index instead of a scan)
            static bool Driving(string line) => line is "SCAN b" or "SCAN sm" || line.StartsWith("SCAN b ", StringComparison.Ordinal) || line.StartsWith("SCAN sm ", StringComparison.Ordinal)
                || line.StartsWith("SEARCH b USING INDEX ux_book_library_url (library_id=?)", StringComparison.Ordinal);
            Assert.Single(plan, Driving);
            Assert.DoesNotContain(plan, line => line.StartsWith("SCAN ", StringComparison.Ordinal) && !Driving(line) && line != "SCAN x"
                && !line.Contains("json_each", StringComparison.Ordinal));
        }

        var deck = await Timed("on deck", () => db.Books.OnDeckAsync(user.Id, restricted, PageRequest.Of(0, 20), cancellationToken: Ct));
        // 1,800 series qualify (read one, none in progress); the restriction hides age ratings 12 to 17 (a third)
        Assert.Equal(1200, deck.TotalElements);
        Assert.All(deck.Content, b => Assert.Equal(2, b.Number));

        // a long list by date reads its page from the index, however many books there are (joining every table made it sort them all)
        var newest = await db.Database.ReadAsync(session =>
        {
            const string where = "b.ignored_reason IS NULL", order = "b.created_date DESC, b.id";
            using var command = session.NewCommand($"EXPLAIN QUERY PLAN SELECT b.id {BookSql.FromFor("$u", null, where, order)} WHERE {where} ORDER BY {order} LIMIT 60");
            using var reader = command.ExecuteReader();
            return reader.Read() ? reader.GetString(3) : "";
        }, Ct);
        Assert.Equal("SCAN b USING INDEX ix_book_created", newest);
        await Timed("books page by date, not counted", () => db.Books.SearchAsync(SearchRequest.Empty, user.Id, all, PageRequest.Of(0, 60, SortOrder.Desc("createdDate")) with { WithTotal = false }, Ct));
        await Timed("books page by date", () => db.Books.SearchAsync(SearchRequest.Empty, user.Id, all, PageRequest.Of(0, 60, SortOrder.Desc("createdDate")), Ct));

        // the recent lists: everything, and a user's newest 1,000 of 50,000 since they marked them as seen
        var added = await Timed("new books", () => db.Books.NewAsync(null, user.Id, all, PageRequest.Of(0, 20), Ct));
        Assert.Equal(SeriesCount * BooksPerSeries, added.TotalElements);
        await db.Database.WriteAsync(session => session.Exec("""
            UPDATE book SET created_date = '2099-01-01T00:00:00.000Z' WHERE id IN (SELECT id FROM book ORDER BY id LIMIT 1000);
            UPDATE series SET created_date = '2099-01-01T00:00:00.000Z' WHERE id IN (SELECT id FROM series ORDER BY id LIMIT 100);
            """), Ct);
        var since = new DateTime(2098, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var unseen = await Timed("new books since", () => db.Books.NewAsync(null, user.Id, all, PageRequest.Of(0, 20), Ct, since));
        Assert.Equal(1000, unseen.TotalElements);
        Assert.Equal(100, (await Timed("new series since", () => db.Series.NewAsync(null, user.Id, all, PageRequest.Of(0, 20), Ct, since))).TotalElements);
        await Timed("updated series since", () => db.Series.UpdatedAsync(null, user.Id, all, PageRequest.Of(0, 20), Ct, since));

        var reading = await Timed("in progress", () => db.Books.InProgressAsync(user.Id, all, PageRequest.Of(0, 20), cancellationToken: Ct));
        Assert.Equal(200, reading.TotalElements);

        var unread = await Timed("unread series count", () => db.Series.SearchAsync(new SearchRequest(new StringCondition(SearchField.ReadStatus, SearchOperator.Is, "UNREAD"), null),
            user.Id, all, PageRequest.Of(0, 1), Ct));
        Assert.Equal(3000, unread.TotalElements);

        var groups = await Timed("alphabetical groups", () => db.Series.AlphabeticalGroupsAsync(SearchRequest.Empty, user.Id, all, Ct));
        Assert.Equal(SeriesCount, groups.Sum(g => g.Count));

        var rows = await Timed("library series rows (client cache)", () => db.Series.ListLibraryRowsAsync(library.Id, user.Id, all, Ct));
        Assert.Equal(SeriesCount, rows!.Series.Count);

        var many = await Timed("200 books by id", () => db.Books.GetManyAsync(Enumerable.Range(1, 200).Select(i => $"B{i:000000000000}01").ToList(), user.Id, all, Ct));
        Assert.Equal(200, many.Count);

        var sync = await Timed("sync 500 changes", () => db.Sync.GetChangesAsync(0, user.Id, all, cancellationToken: Ct));
        Assert.Equal(500, sync.Books.Count);
        Assert.True(sync.HasMore);

        var authors = await Timed("authors", () => db.Referential.AuthorsAsync("author 1", null, ReferentialScope.None, all, Ct));
        Assert.NotEmpty(authors);

        await Timed("sibling", () => db.Books.SiblingInSeriesAsync("B00000000300005", true, user.Id, all, Ct));
        await Timed("pages", () => db.Books.GetPagesAsync("B00000000300005", all, Ct));
    }

    /// <summary>
    /// The browser's series grid pages through a library 60 series at a time. On a database without planner statistics (never
    /// analyzed, as after a first scan) the series cover subquery used to start from every book thumbnail, so each series cost a
    /// pass over all thumbnails, and with OFFSET every skipped series did too: page 50 of 3,000 series took 8 seconds.
    /// </summary>
    [Fact]
    public async Task Deep_series_pages_are_fast_without_planner_statistics()
    {
        const int count = 3_000;
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var user = await db.AddUserAsync();
        await db.Database.WriteAsync(s =>
        {
            s.Command("""
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < $count)
                INSERT INTO series (id, library_id, name, url, file_last_modified, book_count, created_date, last_modified_date)
                SELECT printf('S%012d', i), $lib, 'Series ' || i, '/data/Series ' || i, '2024-01-01T00:00:00.000Z', 3,
                       '2024-01-01T00:00:00.000Z', '2024-01-01T00:00:00.000Z'
                FROM n
                """).P("$count", count).P("$lib", library.Id).ExecuteNonQuery();
            s.Exec("""
                INSERT INTO series_metadata (series_id, title, title_key, title_sort, title_sort_key, books_created_date, books_last_modified_date, created_date, last_modified_date)
                SELECT id, name, lower(name), name, lower(name), created_date, created_date, created_date, created_date FROM series
                """);
            s.Exec("""
                WITH RECURSIVE k(j) AS (SELECT 1 UNION ALL SELECT j + 1 FROM k WHERE j < 3)
                INSERT INTO book (id, series_id, library_id, name, url, number, file_last_modified, created_date, last_modified_date)
                SELECT 'B' || substr(s.id, 2) || j, s.id, s.library_id, s.name || ' #' || j, s.url || '/' || j || '.cbz', j,
                    '2024-01-01T00:00:00.000Z', s.created_date, s.created_date
                FROM series s, k
                """);
            s.Exec("""
                INSERT INTO book_metadata (book_id, title, title_key, number, number_sort, created_date, last_modified_date)
                SELECT id, name, lower(name), CAST(number AS TEXT), number, created_date, created_date FROM book
                """);
            s.Exec("""
                INSERT INTO thumbnail (id, owner_kind, owner_id, type, selected, file_name, media_type, file_size, width, height, created_date, last_modified_date)
                SELECT 'T' || id, 'book', id, 'GENERATED', 1, id || '.jpg', 'image/jpeg', 1000, 200, 300, created_date, created_date FROM book
                """);
            // as after a first scan: no statistics for the planner
            s.Exec("DELETE FROM sqlite_stat1");
        }, Ct);

        foreach (var letter in new[] { "S", "U", "#" })
        {
            var timer = Stopwatch.StartNew();
            await db.Series.SearchAsync(ByLetter(library.Id, letter), user.Id, LibraryAccess.All, SeriesPage(0), Ct);
            output.WriteLine($"letter {letter}: {timer.Elapsed.TotalMilliseconds:F1} ms");
            Assert.True(timer.Elapsed < Bound, $"letter {letter} took {timer.Elapsed.TotalMilliseconds} ms");
        }

        // the cover subquery reads the series' books by ix_book_series, never all book thumbnails
        var plan = await db.Database.ReadAsync(session =>
        {
            using var command = session.NewCommand($"""
                EXPLAIN QUERY PLAN SELECT s.id, {ThumbnailSql.SeriesCoverIdExpression("$u")}
                FROM series s JOIN library l ON l.id = s.library_id
                """);
            command.Parameters.AddWithValue("$u", user.Id);
            var details = new List<string>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                details.Add(reader.GetString(3));
            }
            return details;
        }, Ct);
        output.WriteLine(string.Join("\n", plan));
        Assert.Contains(plan, line => line.Contains("SEARCH cb USING INDEX ix_book_series", StringComparison.Ordinal));
        Assert.DoesNotContain(plan, line => line.Contains("(owner_kind=?)", StringComparison.Ordinal));

        var sort = SortOrder.Asc("metadata.titleSort");
        var first = await db.Series.SearchAsync(SearchRequest.Empty, user.Id, LibraryAccess.All, PageRequest.Of(0, 60, sort), Ct);
        var watch = Stopwatch.StartNew();
        var deep = await db.Series.SearchAsync(SearchRequest.Empty, user.Id, LibraryAccess.All, PageRequest.Of(45, 60, sort), Ct);
        watch.Stop();
        output.WriteLine($"series page 45 of 50: {watch.Elapsed.TotalMilliseconds:F1} ms");
        Assert.True(watch.Elapsed < TimeSpan.FromMilliseconds(500), $"page 45 took {watch.Elapsed.TotalMilliseconds} ms");

        // the page keeps the sort order and every series its cover (the first book's thumbnail)
        Assert.Equal(60, deep.Content.Count);
        Assert.Equal(deep.Content.Select(x => x.Metadata.TitleSort).Order(StringComparer.OrdinalIgnoreCase), deep.Content.Select(x => x.Metadata.TitleSort));
        Assert.True(string.Compare(first.Content[^1].Metadata.TitleSort, deep.Content[0].Metadata.TitleSort, StringComparison.OrdinalIgnoreCase) < 0);
        Assert.All(deep.Content, x => Assert.Equal("TB" + x.Id[1..] + "1", x.ThumbnailId));
    }

    /// <summary>
    /// The browser's search box and search page run a full-text search for series and for books. On a database without planner
    /// statistics (never analyzed, as after a first scan) the book search put the FTS lookup inside the loop over the books and ran
    /// it once per book: a word in every title took 9 seconds on 10,700 books. The matches now drive the query.
    /// </summary>
    [Fact]
    public async Task Full_text_search_is_fast_without_planner_statistics()
    {
        const int count = 1_070;
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var user = await db.AddUserAsync();
        await db.Database.WriteAsync(s =>
        {
            s.Command("""
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < $count)
                INSERT INTO series (id, library_id, name, url, file_last_modified, book_count, created_date, last_modified_date)
                SELECT printf('S%012d', i), $lib, (CASE i % 7 WHEN 0 THEN 'De avonturen van ' WHEN 1 THEN 'Les aventures de ' WHEN 2 THEN 'Asterix ' WHEN 3 THEN 'Die Abenteuer ' WHEN 4 THEN 'Spirou ' WHEN 5 THEN 'Lucky ' ELSE 'Suske en Wiske ' END) || 'Held ' || i,
                    '/data/S' || i, '2024-01-01T00:00:00.000Z', 10, '2024-01-01T00:00:00.000Z', '2024-01-01T00:00:00.000Z'
                FROM n
                """).P("$count", count).P("$lib", library.Id).ExecuteNonQuery();
            s.Exec("""
                INSERT INTO series_metadata (series_id, title, title_key, title_sort, title_sort_key, publisher, books_created_date, books_last_modified_date, created_date, last_modified_date)
                SELECT id, name, lower(name), name, lower(name), 'Dupuis', created_date, created_date, created_date, created_date FROM series
                """);
            s.Exec("""
                WITH RECURSIVE k(j) AS (SELECT 1 UNION ALL SELECT j + 1 FROM k WHERE j < 10)
                INSERT INTO book (id, series_id, library_id, name, url, number, file_size, file_last_modified, created_date, last_modified_date)
                SELECT 'B' || substr(s.id, 2) || printf('%02d', j), s.id, s.library_id, s.name || ' ' || j, s.url || '/' || j || '.cbz', j, 1000000,
                    '2024-01-01T00:00:00.000Z', s.created_date, s.created_date
                FROM series s, k
                """);
            s.Exec("""
                INSERT INTO book_metadata (book_id, title, title_key, number, number_sort, created_date, last_modified_date)
                SELECT id, name, lower(name), CAST(number AS TEXT), number, created_date, created_date FROM book
                """);
            s.Exec("INSERT INTO book_author (book_id, position, name, role) SELECT id, 0, 'Author ' || (rowid % 300), 'writer' FROM book");
            s.Exec("INSERT INTO media (book_id, status, media_type, page_count, created_date, last_modified_date) SELECT id, 'READY', 'application/zip', 48, created_date, created_date FROM book");
            s.Exec("""
                INSERT INTO thumbnail (id, owner_kind, owner_id, type, selected, file_name, media_type, file_size, width, height, created_date, last_modified_date)
                SELECT 'T' || id, 'book', id, 'GENERATED', 1, id || '.jpg', 'image/jpeg', 1000, 200, 300, created_date, created_date FROM book
                """);
            s.Exec("INSERT INTO search_doc (kind, entity_id) SELECT 'series', id FROM series");
            s.Exec("INSERT INTO search_doc (kind, entity_id) SELECT 'book', id FROM book");
            s.Exec("INSERT INTO search_fts (rowid, title, extra) SELECT d.rowid, sm.title, sm.publisher FROM search_doc d JOIN series_metadata sm ON sm.series_id = d.entity_id WHERE d.kind = 'series'");
            s.Exec("INSERT INTO search_fts (rowid, title, extra) SELECT d.rowid, bm.title, 'Author x' FROM search_doc d JOIN book_metadata bm ON bm.book_id = d.entity_id WHERE d.kind = 'book'");
            s.Exec("DELETE FROM sqlite_stat1");
        }, Ct);

        var restricted = LibraryAccess.Only([library.Id], new ContentRestrictions(12, false, [], ["mature"]));
        foreach (var access in new[] { LibraryAccess.All, restricted })
        {
            foreach (var (text, series, books) in new[] { ("held", count, count * 10), ("de", 305, 3050), ("spirou held 5", 16, 297) })
            {
                var watch = Stopwatch.StartNew();
                var seriesPage = await db.Series.SearchAsync(new SearchRequest(null, text), user.Id, access, PageRequest.Of(0, 60), Ct);
                var bookPage = await db.Books.SearchAsync(new SearchRequest(null, text), user.Id, access, PageRequest.Of(0, 60), Ct);
                watch.Stop();
                output.WriteLine($"'{text}': {watch.Elapsed.TotalMilliseconds:F1} ms");
                Assert.Equal((series, books), (seriesPage.TotalElements, bookPage.TotalElements));
                Assert.Equal(Math.Min(60, books), bookPage.Content.Count);
                Assert.True(watch.Elapsed < TimeSpan.FromMilliseconds(500), $"'{text}' took {watch.Elapsed.TotalMilliseconds} ms");
            }
        }
        // the best matches first: the series whose title is just the searched words
        var best = await db.Books.SearchAsync(new SearchRequest(null, "spirou held 4 1"), user.Id, LibraryAccess.All, PageRequest.Of(0, 5), Ct);
        Assert.Equal("Spirou Held 4 1", best.Content[0].Metadata.Title);
        var deep = await db.Books.SearchAsync(new SearchRequest(null, "held"), user.Id, LibraryAccess.All, PageRequest.Of(100, 60), Ct);
        Assert.Equal(60, deep.Content.Count);
        Assert.All(deep.Content, b => Assert.NotNull(b.ThumbnailId));
    }

    [Fact]
    public async Task Emptying_a_large_trash_never_holds_the_database_long()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var user = await db.AddUserAsync();
        await db.Database.WriteAsync(s => Seed(s, library.Id, user.Id), Ct);
        // 2,000 whole series in the trash (20,000 books) and every second book of 1,000 other series
        await db.Database.WriteAsync(s =>
        {
            s.Exec("UPDATE series SET deleted_date = '2024-05-01T00:00:00.000Z' WHERE id <= 'S000000002000'");
            s.Exec("UPDATE book SET deleted_date = '2024-05-01T00:00:00.000Z' WHERE series_id <= 'S000000002000'");
            s.Exec("UPDATE book SET deleted_date = '2024-05-01T00:00:00.000Z' WHERE series_id > 'S000000002000' AND series_id <= 'S000000003000' AND number % 2 = 0");
        }, Ct);
        await db.Database.OptimizeAsync(Ct);

        var watch = Stopwatch.StartNew();
        await db.Scan.EmptyTrashAsync(library.Id, Ct);
        output.WriteLine($"emptied the trash in {watch.ElapsedMilliseconds} ms");

        Assert.Equal(25_000, await db.Database.ReadAsync(s => s.Command("SELECT COUNT(*) FROM book").ScalarLong(), Ct));
        Assert.Equal(3_000, await db.Database.ReadAsync(s => s.Command("SELECT COUNT(*) FROM series").ScalarLong(), Ct));
    }

    /// <summary>
    /// A library's statistics page (GET admin/libraries/{id}/details) reads every book and page of the library. Without planner
    /// statistics (as after a first scan) the queries must still start from the library's books and read each book's pages by key,
    /// never pass over the pages of every library.
    /// </summary>
    [Fact]
    public async Task Library_details_are_fast_without_planner_statistics()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var user = await db.AddUserAsync();
        await db.Database.WriteAsync(s =>
        {
            Seed(s, library.Id, user.Id);
            s.Exec("DELETE FROM sqlite_stat1");
        }, Ct);

        var plans = await db.Database.ReadAsync(session =>
        {
            var details = new List<string>();
            foreach (var command in new[] { LibraryRepository.DetailBooksCommand(session, library.Id), LibraryRepository.DetailPagesCommand(session, library.Id) })
            {
                using (command)
                {
                    command.CommandText = "EXPLAIN QUERY PLAN " + command.CommandText;
                    using var reader = command.ExecuteReader();
                    while (reader.Read())
                    {
                        details.Add(reader.GetString(3));
                    }
                }
            }
            return details;
        }, Ct);
        output.WriteLine(string.Join("\n", plans));
        Assert.Equal(2, plans.Count(line => line.Contains("SEARCH b USING INDEX ux_book_library_url (library_id=?)", StringComparison.Ordinal)));
        Assert.Contains(plans, line => line.Contains("SEARCH p USING PRIMARY KEY (book_key=?)", StringComparison.Ordinal));
        Assert.DoesNotContain(plans, line => line.StartsWith("SCAN p", StringComparison.Ordinal) || line.StartsWith("SCAN md", StringComparison.Ordinal));

        await db.Libraries.DetailStatsAsync(library.Id, Ct); // warm the page cache
        var watch = Stopwatch.StartNew();
        var stats = await db.Libraries.DetailStatsAsync(library.Id, Ct);
        watch.Stop();
        output.WriteLine($"details of 50,000 books with 500,000 pages: {watch.Elapsed.TotalMilliseconds:F1} ms");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"details took {watch.Elapsed.TotalMilliseconds} ms");
        Assert.NotNull(stats);
        Assert.Equal(SeriesCount * BooksPerSeries, stats.FileSizes.Count);
        Assert.Equal(SeriesCount * BooksPerSeries * 10L, stats.PageCounts.Sum);
        Assert.Equal(SeriesCount * BooksPerSeries * 10L, stats.PageImages.Single().Pages);
        Assert.Equal(1_000_010, stats.LargestFiles[0].Value);
        Assert.Equal(LibraryDetails.Standouts, stats.MostPages.Count);
    }

    /// <summary>
    /// The Loose books page plans every loose book among all series of the library and looks for a book of a series that is the same
    /// book. Neither may grow with loose books times series or loose books times books: the names of the series are folded once, and
    /// the same file or ISBN is found through its index, also without planner statistics (as after a first scan).
    /// </summary>
    [Fact]
    public async Task Loose_books_are_fast_without_planner_statistics()
    {
        const int looseCount = 750;
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var user = await db.AddUserAsync();
        await db.Database.WriteAsync(s =>
        {
            Seed(s, library.Id, user.Id);
            s.Exec("UPDATE book SET file_hash = 'hash ' || id");
            s.Exec("UPDATE book_metadata SET isbn = 'isbn ' || book_id");
            // loose books: number 11 of the series their ComicInfo.xml names; the first third are the same file as book 1 of it, the second third have its ISBN
            s.Command($"""
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < {looseCount})
                INSERT INTO series (id, library_id, name, url, file_last_modified, book_count, oneshot, created_date, last_modified_date)
                SELECT printf('L%012d', i), $lib, 'Loose 11', '/data/loose ' || i, '2024-01-01T00:00:00.000Z', 1, 1,
                    '2024-01-01T00:00:00.000Z', '2024-01-01T00:00:00.000Z' FROM n
                """).P("$lib", library.Id).ExecuteNonQuery();
            s.Exec($"""
                INSERT INTO series_metadata (series_id, title, title_key, title_sort, title_sort_key, books_created_date, books_last_modified_date, created_date, last_modified_date)
                SELECT id, name, lower(name), name, lower(name), created_date, created_date, created_date, created_date FROM series WHERE oneshot = 1;
                INSERT INTO book (id, series_id, library_id, name, url, number, file_size, file_last_modified, file_hash, created_date, last_modified_date)
                SELECT 'X' || id, id, library_id, name, url || '.cbz', 1, 1, created_date,
                    CASE WHEN CAST(substr(id, 2) AS INTEGER) <= {looseCount / 3} THEN 'hash B' || substr(id, 2) || '01' ELSE '' END, created_date, created_date
                FROM series WHERE oneshot = 1;
                INSERT INTO book_metadata (book_id, title, title_key, isbn, created_date, last_modified_date)
                SELECT id, name, lower(name),
                    CASE WHEN CAST(substr(series_id, 2) AS INTEGER) BETWEEN {looseCount / 3 + 1} AND {looseCount / 3 * 2} THEN 'isbn B' || substr(series_id, 2) || '01' ELSE '' END,
                    created_date, created_date
                FROM book WHERE id LIKE 'X%';
                INSERT INTO book_comicinfo (book_id, series, created_date, last_modified_date)
                SELECT id, 'Series ' || CAST(substr(series_id, 2) AS INTEGER), created_date, created_date FROM book WHERE id LIKE 'X%';
                DELETE FROM sqlite_stat1;
                """);
        }, Ct);
        // the mover is only for joining books
        var service = new LooseBookService(new LooseBookRepository(db.Database), new ImportRepository(db.Database), db.Libraries, null!,
            NullLogger<LooseBookService>.Instance);

        var watch = Stopwatch.StartNew();
        var suggestions = await service.SuggestAsync(library.Id, LibraryAccess.All, Ct);
        watch.Stop();
        output.WriteLine($"{looseCount} loose books among {SeriesCount} series: {watch.Elapsed.TotalMilliseconds:F1} ms");

        Assert.Equal(looseCount, suggestions!.Count);
        Assert.All(suggestions, suggestion => Assert.Equal("S" + suggestion.Book.SeriesId[1..], suggestion.Plan.Target?.SeriesId));
        Assert.Equal(looseCount / 3, suggestions.Count(suggestion => suggestion.Twin?.Reason == ImportReasons.SameFile));
        Assert.Equal(looseCount / 3, suggestions.Count(suggestion => suggestion.Twin?.Reason == ImportReasons.SameIsbn));
        Assert.All(suggestions.Where(suggestion => suggestion.Twin is not null),
            suggestion => Assert.Equal("B" + suggestion.Book.SeriesId[1..] + "01", suggestion.Twin!.BookId));
        Assert.Equal(looseCount / 3, suggestions.Count(LooseBookService.IsSure));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"loose books took {watch.Elapsed.TotalMilliseconds} ms");
    }

    /// <summary>
    /// The tab numbers of the Libraries page (<c>GET admin/libraries/attention</c>) are counted while someone waits: each repeated
    /// image must be found through the hash index (reading every page per image took minutes on a large library), and the undecided
    /// duplicates may not grow with groups times books. Also without planner statistics.
    /// </summary>
    [Fact]
    public async Task Tab_numbers_are_fast_without_planner_statistics()
    {
        const int images = 1000;
        const int pairs = 5000;
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var user = await db.AddUserAsync();
        await db.Database.WriteAsync(s =>
        {
            Seed(s, library.Id, user.Id);
            s.Exec($"""
                UPDATE library SET hash_pages = 1;
                UPDATE media_page SET file_hash = 'image ' || (book_key % {images}) WHERE number = 10 AND book_key <= {images * 3};
                UPDATE book SET file_hash = 'hash ' || (book_key % {pairs}) WHERE book_key <= {pairs * 2};
                DELETE FROM sqlite_stat1;
                """);
        }, Ct);

        var watch = Stopwatch.StartNew();
        var repeated = await new PageHashRepository(db.Database).CountUnknownAsync(3, Ct);
        var pagesTook = watch.Elapsed;
        watch.Restart();
        var duplicates = await new DuplicateRepository(db.Database).CountUndecidedAsync(LibraryAccess.All, Ct);
        output.WriteLine($"{images} repeated images: {pagesTook.TotalMilliseconds:F1} ms, {pairs} duplicates: {watch.Elapsed.TotalMilliseconds:F1} ms");

        Assert.Equal(images, repeated.All);
        Assert.Equal(images, repeated.Libraries[library.Id]);
        Assert.Equal(pairs, duplicates.All);
        Assert.True(pagesTook < TimeSpan.FromSeconds(2), $"repeated pages took {pagesTook.TotalMilliseconds} ms");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"duplicates took {watch.Elapsed.TotalMilliseconds} ms");
    }

    /// <summary>
    /// Recording a stored CBZ also takes its path from any other book that had it. That book is found through an index: reading
    /// every book of the library per CBZ kept a processor busy for minutes when all CBZs of a library were renamed.
    /// </summary>
    [Fact]
    public async Task Recording_a_stored_cbz_does_not_read_the_whole_library()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var user = await db.AddUserAsync();
        await db.Database.WriteAsync(s =>
        {
            Seed(s, library.Id, user.Id);
            s.Exec("DELETE FROM sqlite_stat1");
        }, Ct);
        var conversions = new ConversionRepository(db.Database);
        await conversions.RecordAsync("B00000000000101", "/data/one.cbz", "stamp", 1, Ct);

        var watch = Stopwatch.StartNew();
        for (var i = 1; i <= 200; i++)
        {
            Assert.True(await conversions.RecordAsync($"B{i:D12}02", $"/data/{i}.cbz", "stamp", 1, Ct));
        }
        watch.Stop();
        output.WriteLine($"200 stored CBZs recorded: {watch.Elapsed.TotalMilliseconds:F1} ms");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"recording took {watch.Elapsed.TotalMilliseconds} ms");

        // the path moves to the other book
        Assert.True(await conversions.RecordAsync("B00000000000103", "/data/one.cbz", "stamp", 1, Ct));
        Assert.Null(await conversions.GetStoredAsync("B00000000000101", Ct));
        Assert.Equal("/data/one.cbz", (await conversions.GetStoredAsync("B00000000000103", Ct))?.File);
    }

    /// <summary>The large library: <see cref="SeriesCount"/> series of <see cref="BooksPerSeries"/> books, as described on the class</summary>
    private static void Seed(DbSession s, string libraryId, string userId)
    {
        s.Command("""
            WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < $count)
            INSERT INTO series (id, library_id, name, url, file_last_modified, book_count, created_date, last_modified_date)
            SELECT printf('S%012d', i), $lib, 'Series ' || i, '/data/Series ' || i, '2024-01-01T00:00:00.000Z', $books,
                   strftime('%Y-%m-%dT%H:%M:%S.000Z', '2024-01-01', '+' || i || ' minutes'), '2024-01-01T00:00:00.000Z'
            FROM n
            """).P("$count", SeriesCount).P("$lib", libraryId).P("$books", BooksPerSeries).ExecuteNonQuery();
        s.Exec("""
            INSERT INTO series_metadata (series_id, title, title_key, title_sort, title_sort_key, publisher, language, age_rating,
                books_created_date, books_last_modified_date, created_date, last_modified_date)
            SELECT id, name, lower(name), name, lower(name), 'Publisher ' || (rowid % 50), CASE WHEN rowid % 2 = 0 THEN 'de' ELSE 'en' END,
                rowid % 18, created_date, created_date, created_date, created_date
            FROM series
            """);
        s.Exec("INSERT INTO series_genre (series_id, genre) SELECT id, 'Genre ' || (rowid % 20) FROM series");
        s.Exec("""
            WITH RECURSIVE k(j) AS (SELECT 1 UNION ALL SELECT j + 1 FROM k WHERE j < 10)
            INSERT INTO book (id, series_id, library_id, name, url, number, file_size, file_last_modified, created_date, last_modified_date)
            SELECT 'B' || substr(s.id, 2) || printf('%02d', j), s.id, s.library_id, s.name || ' #' || j, s.url || '/' || j || '.cbz', j, 1000000 + j,
                '2024-01-01T00:00:00.000Z', s.created_date, s.created_date
            FROM series s, k
            """);
        s.Exec("UPDATE book SET book_key = rowid");
        s.Exec("""
            INSERT INTO book_metadata (book_id, title, title_key, number, number_sort, created_date, last_modified_date, release_date)
            SELECT id, name, lower(name), CAST(number AS TEXT), number, created_date, created_date, printf('%04d-01-01', 1950 + (rowid % 70)) FROM book
            """);
        s.Exec("INSERT INTO book_author (book_id, position, name, role) SELECT id, 0, 'Author ' || (rowid % 300), 'writer' FROM book");
        s.Exec("""
            INSERT INTO series_books_author (series_id, position, name, role)
            SELECT b.series_id, ROW_NUMBER() OVER (PARTITION BY b.series_id ORDER BY a.name) - 1, a.name, a.role
            FROM book_author a JOIN book b ON b.id = a.book_id GROUP BY b.series_id, a.name, a.role
            """);
        s.Exec("INSERT INTO media (book_id, status, media_type, page_count, created_date, last_modified_date) SELECT id, 'READY', 'application/zip', 10, created_date, created_date FROM book");
        s.Exec("""
            WITH RECURSIVE pg(p) AS (SELECT 1 UNION ALL SELECT p + 1 FROM pg WHERE p < 10)
            INSERT INTO media_page (book_key, number, media_type, width, height, file_size, crc32)
            SELECT b.book_key, p, 0, 1000, 1500, 200000, b.book_key * 10 + p FROM book b, pg
            """);
        // the user read book 1 of the first 2,000 series and is on page 3 of book 2 in every tenth of them
        s.Command("""
            INSERT INTO read_progress (user_id, book_id, page, completed, read_date, created_date, last_modified_date)
            SELECT $u, b.id, 10, 1, strftime('%Y-%m-%dT%H:%M:%S.000Z', '2024-03-01', '+' || b.rowid || ' seconds'), '2024-03-01T00:00:00.000Z', '2024-03-01T00:00:00.000Z'
            FROM book b WHERE b.number = 1 AND b.series_id <= 'S000000002000'
            """).P("$u", userId).ExecuteNonQuery();
        s.Command("""
            INSERT INTO read_progress (user_id, book_id, page, completed, read_date, created_date, last_modified_date)
            SELECT $u, b.id, 3, 0, '2024-03-02T00:00:00.000Z', '2024-03-02T00:00:00.000Z', '2024-03-02T00:00:00.000Z'
            FROM book b WHERE b.number = 2 AND b.series_id <= 'S000000002000' AND CAST(substr(b.series_id, 2) AS INTEGER) % 10 = 0
            """).P("$u", userId).ExecuteNonQuery();
        s.Exec("""
            INSERT INTO read_progress_series (user_id, series_id, read_count, in_progress_count, most_recent_read_date)
            SELECT r.user_id, b.series_id, SUM(r.completed = 1), SUM(r.completed = 0), MAX(r.read_date)
            FROM read_progress r JOIN book b ON b.id = r.book_id GROUP BY r.user_id, b.series_id
            """);
        s.Exec("INSERT INTO search_doc (kind, entity_id) SELECT 'series', id FROM series");
        s.Exec("INSERT INTO search_doc (kind, entity_id) SELECT 'book', id FROM book");
        s.Exec("""
            INSERT INTO search_fts (rowid, title, extra)
            SELECT d.rowid, sm.title || ' ' || sm.title_sort, sm.publisher FROM search_doc d JOIN series_metadata sm ON sm.series_id = d.entity_id WHERE d.kind = 'series'
            """);
        s.Exec("""
            INSERT INTO search_fts (rowid, title, extra)
            SELECT d.rowid, bm.title, bm.number FROM search_doc d JOIN book_metadata bm ON bm.book_id = d.entity_id WHERE d.kind = 'book'
            """);
        s.Exec("INSERT INTO change_log (kind, entity_id, created_date) SELECT 'book', id, created_date FROM book");
    }
}
