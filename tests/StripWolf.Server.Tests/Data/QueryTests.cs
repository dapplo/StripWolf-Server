using StripWolf.Server.StripWolfApi;
using StripWolf.Server.Domain;
using StripWolf.Server.Domain.Search;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Tests.Data;

/// <summary>Series and book queries: paging, sorts and every search operator family</summary>
public sealed class QueryTests
{
    private static CancellationToken Ct => TestDatabase.Ct;

    private sealed record Seeded(TestDatabase Db, Library Comics, Library Manga, string UserId,
        string Asterix, string Lucky, string Elfen, string Oneshot, string Naruto);

    /// <summary>Comics: Astérix (3 books, ended, Dargaud, fr, Humor, age 6), Lucky Luke (2 books, ongoing), Elfen (1 book), a one-shot; Manga: Naruto (2 books)</summary>
    private static async Task<Seeded> SeedAsync()
    {
        var db = await TestDatabase.CreateAsync();
        var comics = await db.AddLibraryAsync("Comics");
        var manga = await db.AddLibraryAsync("Manga");
        var user = await db.AddUserAsync();

        var asterix = (await db.AddSeriesAsync(comics, "Astérix", 10, "1", "2", "3")).SeriesId;
        db.Clock.Advance(TimeSpan.FromMinutes(1));
        var lucky = (await db.AddSeriesAsync(comics, "Lucky Luke", 20, "1", "2")).SeriesId;
        db.Clock.Advance(TimeSpan.FromMinutes(1));
        var elfen = (await db.AddSeriesAsync(comics, "Elfen", 5, "Elfen 1")).SeriesId;
        db.Clock.Advance(TimeSpan.FromMinutes(1));
        var t = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var oneshotResult = await db.Scan.ScanSeriesAsync(comics.Id, new ScannedSeries(comics.Root + "/Single.cbz", "Single", t, Oneshot: true),
            [new ScannedBook(comics.Root + "/Single.cbz", "Single", 500, t, Oneshot: true)], Ct);
        await db.Scan.SaveAnalysisAsync(oneshotResult.BooksAdded[0], new MediaAnalysis("ERROR", "application/pdf", "broken", []), Ct);
        db.Clock.Advance(TimeSpan.FromMinutes(1));
        var naruto = (await db.AddSeriesAsync(manga, "Naruto", 8, "1", "2")).SeriesId;

        await db.Scan.ApplySeriesMetadataAsync(asterix, new SeriesMetadataInput
        {
            Status = SeriesStatus.Ended, Publisher = "Dargaud", Language = "fr", Genres = ["Humor", "Adventure"], Tags = ["gaul"],
            AgeRating = 6, TotalBookCount = 3, SharingLabels = ["kids"],
        }, Ct);
        await db.Scan.ApplySeriesMetadataAsync(lucky, new SeriesMetadataInput { Publisher = "Dupuis", Language = "fr", Genres = ["Western"], AgeRating = 10, TotalBookCount = 5 }, Ct);
        await db.Scan.ApplySeriesMetadataAsync(naruto, new SeriesMetadataInput { Publisher = "Carlsen", Language = "de", AgeRating = 12, ReadingDirection = ReadingDirection.RightToLeft }, Ct);

        var asterixBooks = await db.BookIdsAsync(asterix);
        await db.Scan.ApplyBookMetadataAsync(asterixBooks[0], new BookMetadataInput { ReleaseDate = new DateOnly(1961, 1, 1), Authors = [new("Goscinny", "writer")], Tags = ["druid"] }, Ct);
        await db.Scan.ApplyBookMetadataAsync(asterixBooks[1], new BookMetadataInput { ReleaseDate = new DateOnly(1965, 6, 1), Authors = [new("Uderzo", "penciller")] }, Ct);
        await db.Scan.ApplyBookMetadataAsync((await db.BookIdsAsync(naruto))[0], new BookMetadataInput { ReleaseDate = new DateOnly(2024, 4, 1) }, Ct);

        // the user read Astérix 1 completely and is in Lucky Luke 1
        await db.Progress.UpdateAsync(user.Id, asterixBooks[0], new ReadProgressUpdate(null, true), LibraryAccess.All, Ct);
        db.Clock.Advance(TimeSpan.FromMinutes(1));
        await db.Progress.UpdateAsync(user.Id, (await db.BookIdsAsync(lucky))[0], new ReadProgressUpdate(4, null), LibraryAccess.All, Ct);
        return new Seeded(db, comics, manga, user.Id, asterix, lucky, elfen, oneshotResult.SeriesId, naruto);
    }

    private static async Task<List<string>> SeriesTitles(Seeded s, SearchCondition? condition, string? fullText = null, params SortOrder[] sort)
    {
        var page = await s.Db.Series.SearchAsync(new SearchRequest(condition, fullText), s.UserId, LibraryAccess.All,
            PageRequest.Of(0, 100, sort.Length == 0 ? [SortOrder.Asc("metadata.titleSort")] : sort), Ct);
        return page.Content.Select(x => x.Metadata.Title).ToList();
    }

    private static async Task<List<string>> BookNames(Seeded s, SearchCondition? condition)
    {
        var page = await s.Db.Books.SearchAsync(new SearchRequest(condition, null), s.UserId, LibraryAccess.All,
            PageRequest.Of(0, 100, SortOrder.Asc("series"), SortOrder.Asc("metadata.numberSort")), Ct);
        return page.Content.Select(x => x.SeriesTitle + "/" + x.Name).ToList();
    }

    [Fact]
    public async Task A_page_without_the_total_has_the_same_items_and_knows_whether_more_follow()
    {
        var seeded = await SeedAsync();
        await using var db = seeded.Db;
        foreach (var sort in new[] { "metadata.numberSort", "metadata.title", "createdDate", "lastModifiedDate", "series", "media.pagesCount", "readProgress.readDate", "fileSize" })
        {
            for (var number = 0; number < 6; number++)
            {
                var page = PageRequest.Of(number, 3, SortOrder.Desc(sort));
                var counted = await db.Books.SearchAsync(SearchRequest.Empty, seeded.UserId, LibraryAccess.All, page, Ct);
                var uncounted = await db.Books.SearchAsync(SearchRequest.Empty, seeded.UserId, LibraryAccess.All, page with { WithTotal = false }, Ct);
                Assert.Equal(9, counted.TotalElements);
                Assert.Null(uncounted.Total);
                Assert.Equal(counted.Content.Select(book => book.Id), uncounted.Content.Select(book => book.Id));
                Assert.Equal((number < 2, number < 2), (counted.HasMore, uncounted.HasMore));
            }
        }
        var series = await db.Series.SearchAsync(SearchRequest.Empty, seeded.UserId, LibraryAccess.All, PageRequest.Of(0, 5) with { WithTotal = false }, Ct);
        Assert.Equal((5, false, null), (series.Content.Count, series.HasMore, series.Total));
        Assert.Throws<InvalidOperationException>(() => series.TotalElements);
    }

    [Fact]
    public void A_search_joins_only_the_tables_its_condition_and_sort_mention()
    {
        Assert.Equal("FROM book b", BookSql.FromFor("$p0", null, "b.ignored_reason IS NULL AND nbm.title = 'x' AND supm.age_rating < 3"));
        var from = BookSql.FromFor("$p0", null, "(sm.age_rating < 12)", "bm.number_sort, b.id");
        Assert.Contains("JOIN series_metadata sm ", from, StringComparison.Ordinal);
        Assert.Contains("JOIN book_metadata bm ", from, StringComparison.Ordinal);
        Assert.DoesNotContain("JOIN media ", from, StringComparison.Ordinal);
        Assert.Contains("r.user_id = $p0", BookSql.FromFor("$p0", null, "r.completed = 1"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Paging_math_matches_spring()
    {
        var s = await SeedAsync();
        await using var _ = s.Db;
        var p0 = (await s.Db.Series.SearchAsync(SearchRequest.Empty, s.UserId, LibraryAccess.All, PageRequest.Of(0, 2, SortOrder.Asc("metadata.titleSort")), Ct)).ToDto(item => item);
        Assert.Equal(5, p0.TotalElements);
        Assert.Equal(3, p0.TotalPages);
        Assert.Equal(2, p0.NumberOfElements);
        Assert.True(p0.First);
        Assert.False(p0.Last);
        Assert.True(p0.Sort.Sorted);
        Assert.Equal(["Astérix", "Elfen"], p0.Content.Select(x => x.Metadata.Title));

        var p2 = (await s.Db.Series.SearchAsync(SearchRequest.Empty, s.UserId, LibraryAccess.All, PageRequest.Of(2, 2, SortOrder.Asc("metadata.titleSort")), Ct)).ToDto(item => item);
        Assert.True(p2.Last);
        Assert.Equal(1, p2.NumberOfElements);
        Assert.Equal(4, p2.Pageable.Offset);
        Assert.Equal(["Single"], p2.Content.Select(x => x.Metadata.Title));

        var beyond = await s.Db.Series.SearchAsync(SearchRequest.Empty, s.UserId, LibraryAccess.All, PageRequest.Of(9, 2), Ct);
        Assert.Empty(beyond.Content);
        Assert.Equal(5, beyond.TotalElements);

        var unpaged = (await s.Db.Series.SearchAsync(SearchRequest.Empty, s.UserId, LibraryAccess.All, PageRequest.UnpagedSorted(SortOrder.Asc("name")), Ct)).ToDto(item => item);
        Assert.Equal(5, unpaged.Content.Count);
        Assert.Equal(1, unpaged.TotalPages);
        // Komga answers unpaged requests with a page of size max(count, 20)
        Assert.Equal(20, unpaged.Size);
        Assert.True(unpaged.Last);
    }

    [Fact]
    public async Task Sorts_follow_komga_and_unknown_sorts_are_ignored()
    {
        var s = await SeedAsync();
        await using var _ = s.Db;
        Assert.Equal(["Single", "Naruto", "Lucky Luke", "Elfen", "Astérix"], await SeriesTitles(s, null, null, SortOrder.Desc("metadata.titleSort")));
        Assert.Equal(["Naruto", "Single", "Elfen", "Lucky Luke", "Astérix"], await SeriesTitles(s, null, null, SortOrder.Desc("createdDate")));
        Assert.Equal(["Astérix", "Lucky Luke", "Naruto", "Elfen", "Single"], (await SeriesTitles(s, null, null, SortOrder.Desc("booksCount"), SortOrder.Asc("name"))));
        // Komga orders by the latest read date of the user (nulls last for desc)
        Assert.Equal("Lucky Luke", (await SeriesTitles(s, null, null, SortOrder.Desc("readDate")))[0]);

        var unknown = (await s.Db.Series.SearchAsync(SearchRequest.Empty, s.UserId, LibraryAccess.All, PageRequest.Of(0, 20, SortOrder.Asc("nope")), Ct)).ToDto(item => item);
        Assert.Equal(5, unknown.Content.Count);
        Assert.False(unknown.Sort.Sorted);
        Assert.True(unknown.Sort.Unsorted);

        var books = await s.Db.Books.SearchAsync(SearchRequest.Empty, s.UserId, LibraryAccess.All,
            PageRequest.Of(0, 3, SortOrder.Desc("media.pagesCount"), SortOrder.Asc("name")), Ct);
        Assert.Equal([20, 20, 10], books.Content.Select(b => b.Media.PagesCount));
        Assert.Equal(9, books.TotalElements);
    }

    [Fact]
    public async Task Series_string_and_identity_operators()
    {
        var s = await SeedAsync();
        await using var _ = s.Db;
        Assert.Equal(["Naruto"], await SeriesTitles(s, new StringCondition(SearchField.LibraryId, SearchOperator.Is, s.Manga.Id)));
        Assert.Equal(4, (await SeriesTitles(s, new StringCondition(SearchField.LibraryId, SearchOperator.IsNot, s.Manga.Id))).Count);
        // accents and case are ignored
        Assert.Equal(["Astérix"], await SeriesTitles(s, new StringCondition(SearchField.Title, SearchOperator.Is, "ASTERIX")));
        Assert.Equal(["Astérix", "Elfen", "Lucky Luke", "Single"], await SeriesTitles(s, new StringCondition(SearchField.Title, SearchOperator.Contains, "e")));
        Assert.Equal(["Lucky Luke"], await SeriesTitles(s, new StringCondition(SearchField.Title, SearchOperator.BeginsWith, "luc")));
        Assert.Equal(["Astérix", "Elfen", "Naruto", "Single"], await SeriesTitles(s, new StringCondition(SearchField.Title, SearchOperator.DoesNotBeginWith, "luc")));
        Assert.Equal(["Lucky Luke", "Single"], await SeriesTitles(s, new StringCondition(SearchField.Title, SearchOperator.EndsWith, "E")));
        Assert.Equal(["Astérix", "Elfen", "Naruto"], await SeriesTitles(s, new StringCondition(SearchField.Title, SearchOperator.DoesNotEndWith, "e")));
        Assert.Equal(["Elfen", "Lucky Luke", "Naruto"], await SeriesTitles(s, new StringCondition(SearchField.Title, SearchOperator.DoesNotContain, "i")));
        Assert.Equal(["Astérix"], await SeriesTitles(s, new StringCondition(SearchField.TitleSort, SearchOperator.BeginsWith, "aste")));
        Assert.Equal(["Astérix", "Elfen", "Lucky Luke", "Single"], await SeriesTitles(s, new StringCondition(SearchField.Publisher, SearchOperator.IsNot, "carlsen")));
        Assert.Equal(["Astérix"], await SeriesTitles(s, new StringCondition(SearchField.Publisher, SearchOperator.Is, "DARGAUD")));
        Assert.Equal(["Naruto"], await SeriesTitles(s, new StringCondition(SearchField.Language, SearchOperator.Is, "de")));
        Assert.Equal(["Astérix"], await SeriesTitles(s, new StringCondition(SearchField.SeriesStatus, SearchOperator.Is, "ENDED")));
        Assert.Equal(["Astérix"], await SeriesTitles(s, new StringCondition(SearchField.Genre, SearchOperator.Is, "humor")));
        Assert.Equal(["Elfen", "Naruto", "Single"], await SeriesTitles(s, new StringCondition(SearchField.Genre, SearchOperator.IsNull, null)));
        Assert.Equal(["Astérix", "Lucky Luke"], await SeriesTitles(s, new StringCondition(SearchField.Genre, SearchOperator.IsNotNull, null)));
        // series tags include the books' tags
        Assert.Equal(["Astérix"], await SeriesTitles(s, new StringCondition(SearchField.Tag, SearchOperator.Is, "druid")));
        Assert.Equal(["Astérix"], await SeriesTitles(s, new StringCondition(SearchField.SharingLabel, SearchOperator.Is, "kids")));
    }

    [Fact]
    public async Task Series_boolean_numeric_date_author_and_read_status_operators()
    {
        var s = await SeedAsync();
        await using var _ = s.Db;
        Assert.Equal(["Single"], await SeriesTitles(s, new BooleanCondition(SearchField.OneShot, true)));
        Assert.Equal(["Astérix"], await SeriesTitles(s, new BooleanCondition(SearchField.Complete, true)));
        Assert.Equal(["Lucky Luke"], await SeriesTitles(s, new BooleanCondition(SearchField.Complete, false)));
        Assert.Empty(await SeriesTitles(s, new BooleanCondition(SearchField.Deleted, true)));
        // greaterThan/lessThan are inclusive in Komga
        Assert.Equal(["Lucky Luke", "Naruto"], await SeriesTitles(s, new NumericCondition(SearchField.AgeRating, SearchOperator.GreaterThan, 10)));
        Assert.Equal(["Astérix", "Lucky Luke"], await SeriesTitles(s, new NumericCondition(SearchField.AgeRating, SearchOperator.LessThan, 10)));
        Assert.Equal(["Elfen", "Single"], await SeriesTitles(s, new NumericCondition(SearchField.AgeRating, SearchOperator.IsNull, null)));
        Assert.Equal(["Elfen", "Lucky Luke", "Naruto", "Single"], await SeriesTitles(s, new NumericCondition(SearchField.AgeRating, SearchOperator.IsNot, 6)));
        Assert.Equal(["Astérix"], await SeriesTitles(s, new DateCondition(SearchField.ReleaseDate, SearchOperator.Before, new DateTimeOffset(1970, 1, 1, 0, 0, 0, TimeSpan.Zero), null)));
        Assert.Equal(["Naruto"], await SeriesTitles(s, new DateCondition(SearchField.ReleaseDate, SearchOperator.IsInTheLast, null, TimeSpan.FromDays(365))));
        Assert.Equal(["Astérix"], await SeriesTitles(s, new DateCondition(SearchField.ReleaseDate, SearchOperator.IsNotInTheLast, null, TimeSpan.FromDays(365))));
        Assert.Equal(["Elfen", "Lucky Luke", "Single"], await SeriesTitles(s, new DateCondition(SearchField.ReleaseDate, SearchOperator.IsNull, null, null)));
        Assert.Equal(["Astérix"], await SeriesTitles(s, new AuthorCondition(SearchOperator.Is, "Uderzo", null)));
        Assert.Equal(["Astérix"], await SeriesTitles(s, new AuthorCondition(SearchOperator.Is, null, "writer")));
        Assert.Empty(await SeriesTitles(s, new AuthorCondition(SearchOperator.Is, "Uderzo", "writer")));
        Assert.Equal(4, (await SeriesTitles(s, new AuthorCondition(SearchOperator.IsNot, "Goscinny", null))).Count);
        Assert.Equal(["Astérix", "Lucky Luke"], await SeriesTitles(s, new StringCondition(SearchField.ReadStatus, SearchOperator.Is, "IN_PROGRESS")));
        Assert.Equal(["Elfen", "Naruto", "Single"], await SeriesTitles(s, new StringCondition(SearchField.ReadStatus, SearchOperator.Is, "UNREAD")));
        Assert.Empty(await SeriesTitles(s, new StringCondition(SearchField.ReadStatus, SearchOperator.Is, "READ")));
        Assert.Equal(["Astérix", "Lucky Luke"], await SeriesTitles(s, new StringCondition(SearchField.ReadStatus, SearchOperator.IsNot, "UNREAD")));
        // notable entities are not stored
        Assert.Empty(await SeriesTitles(s, new NotableEntityCondition(SearchOperator.Is, "Rome", null)));
    }

    [Fact]
    public async Task All_of_and_any_of_combine_and_empty_conditions_are_neutral()
    {
        var s = await SeedAsync();
        await using var _ = s.Db;
        var comics = new StringCondition(SearchField.LibraryId, SearchOperator.Is, s.Comics.Id);
        var french = new StringCondition(SearchField.Language, SearchOperator.Is, "fr");
        var german = new StringCondition(SearchField.Language, SearchOperator.Is, "de");
        Assert.Equal(["Astérix", "Lucky Luke"], await SeriesTitles(s, new AllOfCondition([comics, french])));
        Assert.Equal(["Astérix", "Lucky Luke", "Naruto"], await SeriesTitles(s, new AnyOfCondition([french, german])));
        Assert.Equal(5, (await SeriesTitles(s, new AllOfCondition([]))).Count);
        Assert.Equal(5, (await SeriesTitles(s, new AnyOfCondition([new AllOfCondition([]), new AnyOfCondition([])]))).Count);
        // poster without type and selected is noCondition: neutral in anyOf
        Assert.Equal(["Naruto"], await SeriesTitles(s, new AnyOfCondition([german, new NotableEntityCondition(SearchOperator.IsNot, "x", null)])));
        Assert.Equal(["Naruto"], await SeriesTitles(s, new AllOfCondition([new AllOfCondition([new AnyOfCondition([german])])])));
    }

    [Fact]
    public async Task Book_operators()
    {
        var s = await SeedAsync();
        await using var _ = s.Db;
        Assert.Equal(["Naruto/1", "Naruto/2"], await BookNames(s, new StringCondition(SearchField.LibraryId, SearchOperator.Is, s.Manga.Id)));
        Assert.Equal(["Elfen/Elfen 1"], await BookNames(s, new StringCondition(SearchField.SeriesId, SearchOperator.Is, s.Elfen)));
        Assert.Equal(["Elfen/Elfen 1"], await BookNames(s, new StringCondition(SearchField.Title, SearchOperator.Contains, "ELF")));
        Assert.Equal(["Single/Single"], await BookNames(s, new BooleanCondition(SearchField.OneShot, true)));
        Assert.Equal(["Single/Single"], await BookNames(s, new StringCondition(SearchField.MediaStatus, SearchOperator.Is, "ERROR")));
        Assert.Equal(["Single/Single"], await BookNames(s, new StringCondition(SearchField.MediaProfile, SearchOperator.Is, "PDF")));
        Assert.Equal(8, (await BookNames(s, new StringCondition(SearchField.MediaProfile, SearchOperator.Is, "DIVINA"))).Count);
        Assert.Equal(["Astérix/2", "Astérix/3", "Lucky Luke/2", "Naruto/2"], await BookNames(s, new AllOfCondition([
            new NumericCondition(SearchField.NumberSort, SearchOperator.GreaterThan, 2),
            new BooleanCondition(SearchField.OneShot, false)])));
        Assert.Equal(["Astérix/1", "Astérix/2"], await BookNames(s, new DateCondition(SearchField.ReleaseDate, SearchOperator.Before, new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero), null)));
        Assert.Equal(["Naruto/1"], await BookNames(s, new DateCondition(SearchField.ReleaseDate, SearchOperator.After, new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero), null)));
        Assert.Equal(["Astérix/1"], await BookNames(s, new StringCondition(SearchField.Tag, SearchOperator.Is, "DRUID")));
        Assert.Equal(["Astérix/2"], await BookNames(s, new AuthorCondition(SearchOperator.Is, "Uderzo", "penciller")));
        Assert.Equal(["Astérix/1"], await BookNames(s, new StringCondition(SearchField.ReadStatus, SearchOperator.Is, "READ")));
        Assert.Equal(["Lucky Luke/1"], await BookNames(s, new StringCondition(SearchField.ReadStatus, SearchOperator.Is, "IN_PROGRESS")));
        Assert.Equal(7, (await BookNames(s, new StringCondition(SearchField.ReadStatus, SearchOperator.Is, "UNREAD"))).Count);
        Assert.Empty(await BookNames(s, new BooleanCondition(SearchField.Deleted, true)));
        Assert.Empty(await BookNames(s, new PosterCondition(SearchOperator.Is, ThumbnailType.Generated, null)));
        Assert.Equal(9, (await BookNames(s, new PosterCondition(SearchOperator.IsNot, null, null))).Count);
    }

    [Fact]
    public async Task Unsupported_fields_for_a_target_are_rejected()
    {
        var s = await SeedAsync();
        await using var _ = s.Db;
        await Assert.ThrowsAsync<NotSupportedException>(() => s.Db.Series.SearchAsync(
            new SearchRequest(new NumericCondition(SearchField.NumberSort, SearchOperator.Is, 1), null), s.UserId, LibraryAccess.All, PageRequest.Of(0, 20), Ct));
    }

    [Fact]
    public async Task Collection_and_read_list_conditions_and_their_number_sorts()
    {
        var s = await SeedAsync();
        await using var _ = s.Db;
        var collection = await s.Db.Collections.CreateAsync(new CollectionCreation { Name = "Favs", Ordered = true, SeriesIds = [s.Naruto, s.Asterix] }, Ct);
        var page = await s.Db.Series.SearchAsync(new SearchRequest(new StringCondition(SearchField.CollectionId, SearchOperator.Is, collection.Id), null),
            s.UserId, LibraryAccess.All, PageRequest.Of(0, 20, SortOrder.Asc("collection.number")), Ct);
        Assert.Equal(["Naruto", "Astérix"], page.Content.Select(x => x.Metadata.Title));
        Assert.Equal(3, (await SeriesTitles(s, new StringCondition(SearchField.CollectionId, SearchOperator.IsNot, collection.Id))).Count);

        var naruto = await s.Db.BookIdsAsync(s.Naruto);
        var asterix = await s.Db.BookIdsAsync(s.Asterix);
        var list = await s.Db.ReadLists.CreateAsync(new ReadListCreation { Name = "Mix", BookIds = [naruto[1], asterix[0], naruto[0]] }, Ct);
        var books = await s.Db.Books.SearchAsync(new SearchRequest(new StringCondition(SearchField.ReadListId, SearchOperator.Is, list.Id), null),
            s.UserId, LibraryAccess.All, PageRequest.Of(0, 20, SortOrder.Asc("readList.number")), Ct);
        Assert.Equal([naruto[1], asterix[0], naruto[0]], books.Content.Select(b => b.Id));
        var viaList = await s.Db.Books.OfReadListAsync(list.Id, null, s.UserId, LibraryAccess.All, PageRequest.Of(0, 20), Ct);
        Assert.Equal([naruto[1], asterix[0], naruto[0]], viaList.Content.Select(b => b.Id));
    }

    [Fact]
    public async Task Alphabetical_groups_and_latest_new_updated()
    {
        var s = await SeedAsync();
        await using var _ = s.Db;
        var groups = await s.Db.Series.AlphabeticalGroupsAsync(SearchRequest.Empty, s.UserId, LibraryAccess.All, Ct);
        Assert.Equal(["a:1", "e:1", "l:1", "n:1", "s:1"], groups.Select(g => $"{g.Group}:{g.Count}"));

        var latest = await s.Db.Series.LatestAsync(null, s.UserId, LibraryAccess.All, PageRequest.Of(0, 2), Ct);
        Assert.Equal(2, latest.Content.Count);
        var newest = await s.Db.Series.NewAsync(null, s.UserId, LibraryAccess.All, PageRequest.Of(0, 1), Ct);
        Assert.Equal("Naruto", newest.Content[0].Metadata.Title);
        var updated = await s.Db.Series.UpdatedAsync(null, s.UserId, LibraryAccess.All, PageRequest.Of(0, 20), Ct);
        Assert.NotNull(updated);
        var latestBooks = await s.Db.Books.LatestAsync(s.UserId, LibraryAccess.All, PageRequest.Of(0, 3), Ct);
        Assert.Equal(3, latestBooks.Content.Count);
        Assert.Equal(9, latestBooks.TotalElements);
    }

    [Fact]
    public async Task Series_of_a_library_with_the_users_counters()
    {
        var s = await SeedAsync();
        await using var _ = s.Db;
        var search = new SearchRequest(new StringCondition(SearchField.LibraryId, SearchOperator.Is, s.Comics.Id), null);
        var series = (await s.Db.Series.SearchAsync(search, s.UserId, LibraryAccess.All, PageRequest.Of(0, 20), Ct)).Content;
        Assert.Equal(4, series.Count);
        var asterix = series.Single(one => one.Id == s.Asterix);
        Assert.Equal((3, 1, 0), (asterix.BooksCount, asterix.BooksReadCount, asterix.BooksInProgressCount));
        Assert.Equal(1, series.Single(one => one.Id == s.Lucky).BooksInProgressCount);
        Assert.True(series.Single(one => one.Id == s.Oneshot).Oneshot);
        Assert.Empty((await s.Db.Series.SearchAsync(search, s.UserId, LibraryAccess.Only([s.Manga.Id]), PageRequest.Of(0, 20), Ct)).Content);
    }
}
