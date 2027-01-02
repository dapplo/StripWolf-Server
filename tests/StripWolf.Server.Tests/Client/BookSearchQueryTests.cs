using System.Text;
using StripWolf.Server.Client.Logic;
using StripWolf.Server.Domain.Search;

namespace StripWolf.Server.Tests.Client;

public class BookSearchQueryTests
{
    private static SearchRequest Parse(BookSearchQuery query) =>
        SearchRequestParser.Parse(Encoding.UTF8.GetBytes(query.ToJson()), SearchTarget.Book);

    [Fact]
    public void Url_round_trips_and_drops_invalid_values()
    {
        var query = BookSearchQuery.Parse("?q=wolf&file=Kuifje%20&isbn=NO&format=cbr&pagesMin=20&sizeMax=1.5&heightMax=-3&manga=maybe&barcode=x&sort=pages&dir=desc&page=3&unknown=1");

        Assert.Equal("wolf", query["q"]);
        Assert.Equal("Kuifje", query["file"]);
        Assert.Equal("no", query["isbn"]);
        Assert.Equal("CBR", query["format"]);
        Assert.Equal("", query["heightMax"]);
        Assert.Equal("", query["manga"]);
        Assert.Equal("", query["barcode"]);
        Assert.Equal("pages", query.Sort);
        Assert.True(query.Descending);
        Assert.Equal(2, query.Page);
        Assert.Equal(6, query.Count);
        Assert.Equal("q=wolf&file=Kuifje&isbn=no&format=CBR&pagesMin=20&sizeMax=1.5&sort=pages&dir=desc&page=3", query.ToQueryString());
        Assert.Equal(query.ToQueryString(), BookSearchQuery.Parse(query.ToQueryString()).ToQueryString());
    }

    [Fact]
    public void Body_is_accepted_by_the_server_parser()
    {
        var query = BookSearchQuery.Parse("q=wolf&library=L1&file=a&author=Herg%C3%A9&isbn=no&comicInfo=yes&format=PDF&pagesMin=20&pagesMax=40&sizeMin=0.5&heightMax=1199&double=no");
        var request = Parse(query);

        Assert.Equal("wolf", request.FullTextSearch);
        var all = Assert.IsType<AllOfCondition>(request.Condition);
        Assert.Contains(new BooleanCondition(SearchField.Deleted, false), all.Conditions);
        Assert.Contains(new StringCondition(SearchField.LibraryId, SearchOperator.Is, "L1"), all.Conditions);
        Assert.Contains(new StringCondition(SearchField.FileName, SearchOperator.Contains, "a"), all.Conditions);
        Assert.Contains(new StringCondition(SearchField.AuthorName, SearchOperator.Contains, "Hergé"), all.Conditions);
        Assert.Contains(new StringCondition(SearchField.Isbn, SearchOperator.IsNull, null), all.Conditions);
        Assert.Contains(new BooleanCondition(SearchField.ComicInfo, true), all.Conditions);
        Assert.Contains(new StringCondition(SearchField.FileFormat, SearchOperator.Is, "PDF"), all.Conditions);
        Assert.Contains(new NumericCondition(SearchField.PageCount, SearchOperator.GreaterThan, 20), all.Conditions);
        Assert.Contains(new NumericCondition(SearchField.PageCount, SearchOperator.LessThan, 40), all.Conditions);
        Assert.Contains(new NumericCondition(SearchField.FileSize, SearchOperator.GreaterThan, 512 * 1024), all.Conditions);
        Assert.Contains(new NumericCondition(SearchField.PageHeight, SearchOperator.LessThan, 1199), all.Conditions);
        Assert.Contains(new BooleanCondition(SearchField.DoublePage, false), all.Conditions);
        Assert.Equal(12, all.Conditions.Count);
    }

    [Fact]
    public void Not_identified_is_neither_an_isbn_nor_an_issue_upc()
    {
        Assert.Equal("books/search?library=L1&identified=no", LibraryDetailsView.NotIdentifiedLink("L1"));
        var all = Assert.IsType<AllOfCondition>(Parse(BookSearchQuery.Parse("identified=no")).Condition);
        Assert.Equal(
        [
            new BooleanCondition(SearchField.Deleted, false),
            new StringCondition(SearchField.Isbn, SearchOperator.IsNull, null),
            new StringCondition(SearchField.Upc, SearchOperator.IsNull, null),
        ], all.Conditions);

        all = Assert.IsType<AllOfCondition>(Parse(BookSearchQuery.Parse("identified=yes")).Condition);
        Assert.Equal(2, all.Conditions.Count);
        var any = Assert.IsType<AnyOfCondition>(all.Conditions[1]);
        Assert.Equal(
        [
            new StringCondition(SearchField.Isbn, SearchOperator.IsNotNull, null),
            new StringCondition(SearchField.Upc, SearchOperator.IsNotNull, null),
        ], any.Conditions);
    }

    [Fact]
    public void Deleted_books_are_left_out_unless_asked_for()
    {
        var all = Assert.IsType<AllOfCondition>(Parse(BookSearchQuery.Empty).Condition);
        Assert.Equal([new BooleanCondition(SearchField.Deleted, false)], all.Conditions);
        all = Assert.IsType<AllOfCondition>(Parse(BookSearchQuery.Parse("deleted=yes")).Condition);
        Assert.Equal([new BooleanCondition(SearchField.Deleted, true)], all.Conditions);
    }

    [Fact]
    public void Added_days_are_whole_days_of_the_local_time_zone()
    {
        var query = BookSearchQuery.Parse("added=30&addedFrom=2026-03-01&addedTo=2026-03-29");
        Assert.Equal("added=30&addedFrom=2026-03-01&addedTo=2026-03-29", query.ToQueryString());
        var all = Assert.IsType<AllOfCondition>(Parse(query).Condition);
        static DateTimeOffset Local(int year, int month, int day) => new DateTimeOffset(new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Local)).ToUniversalTime();
        Assert.Equal(
        [
            new BooleanCondition(SearchField.Deleted, false),
            new DateCondition(SearchField.CreatedDate, SearchOperator.IsInTheLast, null, TimeSpan.FromDays(30)),
            new DateCondition(SearchField.CreatedDate, SearchOperator.After, Local(2026, 3, 1), null),
            // the last day counts too
            new DateCondition(SearchField.CreatedDate, SearchOperator.Before, Local(2026, 3, 30), null),
        ], all.Conditions);

        // half-typed years, other formats and unknown periods are dropped
        Assert.Equal(0, BookSearchQuery.Parse("added=8&addedFrom=0002-01-01&addedTo=29.03.2026").Count);
    }

    [Fact]
    public void Everyday_filters_are_not_expert_filters()
    {
        Assert.Equal(["q", "library", "added", "addedFrom", "addedTo", "title", "author", "person", "publisher", "manga", "read"],
            BookSearchQuery.Filters.Where(f => !f.Expert).Select(f => f.Key));
        Assert.False(BookSearchQuery.Parse("q=wolf&added=7&read=UNREAD").HasExpert);
        Assert.True(BookSearchQuery.Parse("q=wolf&format=CBR").HasExpert);
    }

    [Fact]
    public void Every_filter_with_values_matches_the_server()
    {
        foreach (var filter in BookSearchQuery.Filters.Where(f => f.Values is not null && f.Kind == BookSearchQuery.Kind.Is))
        {
            foreach (var value in filter.Values!)
            {
                Parse(BookSearchQuery.Empty.With(filter.Key, value));
            }
        }
        Assert.Equal(BookSearchValues.FileFormats, BookSearchQuery.Filters.Single(f => f.Key == "format").Values);
        Assert.Equal(BookSearchValues.IsbnSources, BookSearchQuery.Filters.Single(f => f.Key == "isbnSource").Values);
        Assert.Equal(BookSearchValues.BarcodeResults, BookSearchQuery.Filters.Single(f => f.Key == "barcode").Values);
        Assert.Equal(BookSearchValues.IsbnLookupResults, BookSearchQuery.Filters.Single(f => f.Key == "isbnLookup").Values);
        Assert.Equal(BookSearchValues.PanelStates, BookSearchQuery.Filters.Single(f => f.Key == "panels").Values);
    }

    [Fact]
    public void Sorting_flips_on_the_same_column_and_resets_the_page()
    {
        var query = BookSearchQuery.Parse("page=4");
        Assert.Equal("series,asc;metadata.numberSort,asc", query.KomgaSort);
        var bySize = query.SortBy("size");
        Assert.Equal(0, bySize.Page);
        Assert.Equal("fileSize,asc;series,asc", bySize.KomgaSort);
        Assert.Equal("fileSize,desc;series,asc", bySize.SortBy("size").KomgaSort);
        Assert.Same(query, query.SortBy("nope"));
        // filters and presets go back to the first page and keep the sort
        var filtered = bySize.WithPage(2).With(("isbn", "no"), ("barcode", "NONE"));
        Assert.Equal(0, filtered.Page);
        Assert.Equal("isbn=no&barcode=NONE&sort=size", filtered.ToQueryString());
        Assert.Equal("sort=size", filtered.Cleared().ToQueryString());
    }
}
