using StripWolf.Server.Domain;
using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Endpoints.Search;
using System.Text;
using StripWolf.Server.Domain.Search;
using StripWolf.Server.Persistence;
using StripWolf.Server.Persistence.Repositories;

namespace StripWolf.Server.Tests.Data;

/// <summary>ComicInfo values beyond Komga's: per-page data, the comicInfo block, its lists and the StripWolf search conditions</summary>
public sealed class ComicInfoDataTests
{
    private static CancellationToken Ct => TestDatabase.Ct;

    private static SearchRequest Book(string json) => SearchRequestParser.Parse(Encoding.UTF8.GetBytes(json), SearchTarget.Book);

    private static async Task<List<string>> NamesAsync(TestDatabase db, string json, string? fullText = null)
    {
        var search = Book(json);
        var page = await db.Books.SearchAsync(search with { FullTextSearch = fullText ?? search.FullTextSearch }, "u", LibraryAccess.All, PageRequest.Of(0, 100), Ct);
        return page.Content.Select(b => b.Name).Order(StringComparer.Ordinal).ToList();
    }

    [Fact]
    public async Task Pages_keep_types_double_page_and_bookmarks()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var result = await db.AddSeriesAsync(library, "S", 1, "1");
        var bookId = result.BooksAdded[0];
        await db.Scan.SaveAnalysisAsync(bookId, new MediaAnalysis("READY", "application/zip", "",
        [
            new MediaPageInput("a.jpg", "image/jpeg", 800, 1200, 10, PageType: "InnerCover"),
            new MediaPageInput("b.jpg", "image/jpeg", 800, 1200, 10, PageType: "FrontCover", Bookmark: "Cover"),
            new MediaPageInput("c.jpg", "image/jpeg", 800, 1200, 10, DoublePage: true),
            new MediaPageInput("d.jpg", "image/jpeg", null, null, 10, PageType: "Story Advertisement"),
        ]), Ct);

        var pages = (await db.Books.GetPagesAsync(bookId, LibraryAccess.All, Ct))!;
        Assert.Equal(["InnerCover", "FrontCover", null, "Story Advertisement"], pages.Select(p => p.Type));
        Assert.Equal([false, false, true, false], pages.Select(p => p.DoublePage));
        Assert.Equal([null, "Cover", null, null], pages.Select(p => p.Bookmark));

        // a metadata refresh replaces the page data; declared sizes only fill unknown ones; the cover page is reported
        var refresh = await db.Scan.ApplyPageMetadataAsync(bookId,
        [
            new PageMetadataInput(1, "FrontCover", false, null, 1, 1),
            new PageMetadataInput(4, "Deleted", true, "End", 640, 960),
            new PageMetadataInput(99, "Story", false, null, null, null),
        ], Ct);
        Assert.Equal(new PageMetadataResult(true, 2, 1), refresh);
        pages = (await db.Books.GetPagesAsync(bookId, LibraryAccess.All, Ct))!;
        Assert.Equal(["FrontCover", null, null, "Deleted"], pages.Select(p => p.Type));
        Assert.Equal([false, false, false, true], pages.Select(p => p.DoublePage));
        Assert.Equal([800, 800, 800, 640], pages.Select(p => p.Width));
        Assert.Equal(960, pages[3].Height);

        Assert.False((await db.Scan.ApplyPageMetadataAsync("nope", [], Ct)).Found);
    }

    [Fact]
    public async Task ComicInfo_block_is_stored_replaced_and_removed()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var result = await db.AddSeriesAsync(library, "S", 3, "1", "2");
        var (first, second) = (result.BooksAdded[0], result.BooksAdded[1]);

        // without a ComicInfo.xml: null
        Assert.Null((await db.Books.GetAsync(first, "u", LibraryAccess.All, Ct))!.Metadata.ComicInfo);

        Assert.True(await db.Scan.SaveComicInfoAsync(first, new ComicInfoInput
        {
            Imprint = "Vertigo",
            Volume = 2,
            CommunityRating = 4.25m,
            BlackAndWhite = "No",
            Manga = "YesAndRightToLeft",
            StoryArc = "Arc",
            Characters = ["Ada", "Bob", "ada", " "],
            Teams = ["Crew"],
            Locations = ["Harbor", "Moon"],
        }, Ct));
        var info = (await db.Books.GetAsync(first, "u", LibraryAccess.All, Ct))!.Metadata.ComicInfo!;
        Assert.Equal("Vertigo", info.Imprint);
        Assert.Equal(2, info.Volume);
        Assert.Equal(4.25m, info.CommunityRating);
        Assert.Equal("No", info.BlackAndWhite);
        Assert.Equal("YesAndRightToLeft", info.Manga);
        Assert.Equal(["Ada", "Bob"], info.Characters);
        Assert.Equal(["Crew"], info.Teams);
        Assert.Equal(["Harbor", "Moon"], info.Locations);
        Assert.Null(info.Notes);

        // lists come back for book lists too (one query for all children)
        await db.Scan.SaveComicInfoAsync(second, new ComicInfoInput { Characters = ["Cleo"] }, Ct);
        var books = await db.Books.OfSeriesAsync(result.SeriesId, null, "u", LibraryAccess.All, PageRequest.Of(0, 20), Ct);
        Assert.Equal([["Ada", "Bob"], ["Cleo"]], books.Content.Select(b => b.Metadata.ComicInfo!.Characters));

        // replaced as a whole, then removed
        await db.Scan.SaveComicInfoAsync(first, new ComicInfoInput { Format = "TPB" }, Ct);
        info = (await db.Books.GetAsync(first, "u", LibraryAccess.All, Ct))!.Metadata.ComicInfo!;
        Assert.Equal("TPB", info.Format);
        Assert.Null(info.Imprint);
        Assert.Empty(info.Characters);
        await db.Scan.SaveComicInfoAsync(first, null, Ct);
        Assert.Null((await db.Books.GetAsync(first, "u", LibraryAccess.All, Ct))!.Metadata.ComicInfo);
        Assert.False(await db.Scan.SaveComicInfoAsync("missing", null, Ct));
    }

    [Fact]
    public async Task StripWolf_conditions_filter_books()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var result = await db.AddSeriesAsync(library, "S", 2, "1", "2", "3");
        var ids = await db.BookIdsAsync(result.SeriesId);
        await db.Scan.SaveComicInfoAsync(ids[0], new ComicInfoInput { Characters = ["Ada Lovelace"], Teams = ["Crew"], Locations = ["Nordhafen"] }, Ct);
        await db.Scan.SaveComicInfoAsync(ids[1], new ComicInfoInput { Characters = ["Bob"] }, Ct);
        await db.Scan.SaveAnalysisAsync(ids[2], new MediaAnalysis("READY", "application/zip", "",
        [
            new MediaPageInput("a.jpg", "image/jpeg", 1, 1, 1, PageType: "Story FrontCover"),
            new MediaPageInput("b.jpg", "image/jpeg", 1, 1, 1, PageType: "Advertisement"),
        ]), Ct);

        Assert.Equal(["1"], await NamesAsync(db, """{"condition":{"character":{"operator":"is","value":"ada lovelace"}}}"""));
        Assert.Equal(["2", "3"], await NamesAsync(db, """{"condition":{"character":{"operator":"isNot","value":"Ada Lovelace"}}}"""));
        Assert.Equal(["3"], await NamesAsync(db, """{"condition":{"character":{"operator":"isNull"}}}"""));
        Assert.Equal(["1", "2"], await NamesAsync(db, """{"condition":{"character":{"operator":"isNotNull"}}}"""));
        Assert.Equal(["1"], await NamesAsync(db, """{"condition":{"team":{"operator":"is","value":"Crew"}}}"""));
        Assert.Equal(["1"], await NamesAsync(db, """{"condition":{"location":{"operator":"is","value":"NORDHAFEN"}}}"""));
        Assert.Equal(["3"], await NamesAsync(db, """{"condition":{"pageType":{"operator":"is","value":"frontcover"}}}"""));
        Assert.Equal(["3"], await NamesAsync(db, """{"condition":{"pageType":{"operator":"is","value":"Advertisement"}}}"""));
        Assert.Equal(["1", "2"], await NamesAsync(db, """{"condition":{"pageType":{"operator":"isNot","value":"Story"}}}"""));
        Assert.Empty(await NamesAsync(db, """{"condition":{"pageType":{"operator":"is","value":"Deleted"}}}"""));
        // combined with a Komga condition, and the names are in the full-text index
        Assert.Equal(["1"], await NamesAsync(db, """{"condition":{"allOf":[{"team":{"operator":"is","value":"Crew"}},{"deleted":{"operator":"isFalse"}}]}}"""));
        Assert.Equal(["1"], await NamesAsync(db, "{}", "nordhafen"));
    }

    [Fact]
    public void StripWolf_conditions_are_validated_and_books_only()
    {
        Assert.Throws<SearchRequestException>(() => Book("""{"condition":{"pageType":{"operator":"is","value":"Banana"}}}"""));
        Assert.Throws<SearchRequestException>(() => Book("""{"condition":{"pageType":{"operator":"isNull"}}}"""));
        Assert.Throws<SearchRequestException>(() =>
            SearchRequestParser.Parse(Encoding.UTF8.GetBytes("""{"condition":{"character":{"operator":"is","value":"Ada"}}}"""), SearchTarget.Series));
        var parsed = Book("""{"condition":{"pageType":{"operator":"is","value":"backcover"}}}""");
        Assert.Equal(new StringCondition(SearchField.PageType, SearchOperator.Is, "BackCover"), parsed.Condition);
    }
}
