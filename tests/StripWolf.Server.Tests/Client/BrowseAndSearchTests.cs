using System.Text.Json;
using StripWolf.Server.Client.Logic;
using StripWolf.Server.Client.Services;
using StripWolf.Server.Domain.Search;

namespace StripWolf.Server.Tests.Client;

public class SearchBodyTests
{
    [Fact]
    public void ALetterIsWhatTheSortTitleBeginsWith()
    {
        static SearchCondition[] Parse(string? letter) =>
            [.. Assert.IsType<AllOfCondition>(SearchRequestParser.Parse(System.Text.Encoding.UTF8.GetBytes(new SearchBody().Is("libraryId", "L1").TitleLetter(letter).ToJson()), SearchTarget.Series).Condition).Conditions];

        Assert.Equal(new StringCondition(SearchField.TitleSort, SearchOperator.BeginsWith, "U"), Parse("U")[1]);
        var others = Parse("#");
        Assert.Equal(27, others.Length);
        Assert.Equal(new StringCondition(SearchField.TitleSort, SearchOperator.DoesNotBeginWith, "z"), others[^1]);
        Assert.Single(Parse(null));
    }

    [Fact]
    public void BuildsAKomgaConditionTheServerParserAccepts()
    {
        var json = new SearchBody()
            .Is("libraryId", "L1")
            .AnyOf("genre", ["Action", "Drama"])
            .AnyOf("readStatus", ["UNREAD"])
            .AnyOf("ageRating", ["12", "None"])
            .FullText("  wolf  ")
            .ToJson();

        var request = SearchRequestParser.Parse(System.Text.Encoding.UTF8.GetBytes(json), SearchTarget.Series);

        Assert.Equal("wolf", request.FullTextSearch);
        var all = Assert.IsType<AllOfCondition>(request.Condition);
        Assert.Equal(4, all.Conditions.Count);
        Assert.Equal(new StringCondition(SearchField.LibraryId, SearchOperator.Is, "L1"), all.Conditions[0]);
        var genres = Assert.IsType<AnyOfCondition>(all.Conditions[1]);
        Assert.Equal(2, genres.Conditions.Count);
        var ages = Assert.IsType<AnyOfCondition>(all.Conditions[3]);
        Assert.Equal(new NumericCondition(SearchField.AgeRating, SearchOperator.Is, 12), ages.Conditions[0]);
        Assert.Equal(new NumericCondition(SearchField.AgeRating, SearchOperator.IsNull, null), ages.Conditions[1]);
    }

    [Fact]
    public void WithoutTrashLeavesOutDeletedSeriesAndBooks()
    {
        var json = new SearchBody().WithoutTrash().Is("libraryId", "L1").ToJson();

        var request = SearchRequestParser.Parse(System.Text.Encoding.UTF8.GetBytes(json), SearchTarget.Series);

        var all = Assert.IsType<AllOfCondition>(request.Condition);
        Assert.Equal(new BooleanCondition(SearchField.Deleted, false), all.Conditions[0]);
        Assert.Equal(new StringCondition(SearchField.LibraryId, SearchOperator.Is, "L1"), all.Conditions[1]);
    }

    [Fact]
    public void ValuesAreEscapedNotConcatenated()
    {
        var json = new SearchBody().Is("title", "a\"},{\"x").ToJson();
        using var doc = JsonDocument.Parse(json);
        var leaf = doc.RootElement.GetProperty("condition").GetProperty("allOf")[0].GetProperty("title");
        Assert.Equal("a\"},{\"x", leaf.GetProperty("value").GetString());
    }

    [Fact]
    public void EmptyBodyIsAnEmptyAllOf()
    {
        Assert.Equal("{\"condition\":{\"allOf\":[]}}", new SearchBody().ToJson());
    }

    [Fact]
    public void CharacterLinkBuildsTheStripWolfCondition()
    {
        var json = new SearchBody().Is("character", "Ada Harbor").ToJson();
        var parsed = SearchRequestParser.Parse(System.Text.Encoding.UTF8.GetBytes(json), SearchTarget.Book);
        var all = Assert.IsType<AllOfCondition>(parsed.Condition);
        Assert.Equal(new StringCondition(SearchField.Character, SearchOperator.Is, "Ada Harbor"), Assert.Single(all.Conditions));
    }
}

public class BrowseQueryTests
{
    [Fact]
    public void RoundTripsThroughTheQueryString()
    {
        var query = BrowseQuery.From("added", "desc", ["UNREAD", "BOGUS"], ["Sci-Fi & Fantasy"], null, null, ["en"], ["12"], null);
        Assert.Equal(["UNREAD"], query.ReadStatus);
        Assert.Equal("createdDate,desc", query.KomgaSort);
        Assert.Equal("sort=added&dir=desc&read=UNREAD&genre=Sci-Fi%20%26%20Fantasy&language=en&age=12", query.ToQueryString());
    }

    [Fact]
    public void DefaultsAreOmittedAndUnknownSortFallsBack()
    {
        var query = BrowseQuery.From("bogus", null, null, null, null, null, null, null, "M");
        Assert.Equal("metadata.titleSort,asc", query.KomgaSort);
        Assert.Equal("letter=M", query.ToQueryString());
        Assert.Null(BrowseQuery.From(null, null, null, null, null, null, null, null, "MM").Letter);
    }

    [Fact]
    public void ToggleAddsRemovesAndKeepsTheLetter()
    {
        var query = new BrowseQuery { Letter = "B" }.Toggle("genre", "Drama");
        Assert.Equal(["Drama"], query.Genres);
        Assert.Equal("B", query.Letter);
        Assert.Empty(query.Toggle("genre", "Drama").Genres);
    }
}

public class SearchScopeTests
{
    [Theory]
    [InlineData("", null, null)]
    [InlineData("library:L1", "L1", null)]
    [InlineData("shelf:S1", null, "S1")]
    [InlineData("library:", null, null)]
    [InlineData("other:X", null, null)]
    public void The_picker_value_round_trips(string value, string? library, string? shelf)
    {
        var scope = SearchScope.Parse(value);
        Assert.Equal((library, shelf), (scope.LibraryId, scope.ShelfId));
        Assert.Equal(scope, SearchScope.Parse(scope.Value));
    }

    [Fact]
    public void The_results_page_keeps_the_scope_in_its_url()
    {
        Assert.Equal("", SearchScope.Everywhere.Query);
        Assert.Equal("&library=a%20b", SearchScope.Library("a b").Query);
        Assert.Equal(SearchScope.Shelf("s"), SearchScope.FromQuery(null, "s"));
        Assert.Equal(SearchScope.Library("l"), SearchScope.FromQuery("l", "s"));
        Assert.True(SearchScope.FromQuery(" ", "").IsEverywhere);
    }

    [Fact]
    public void A_shelf_scope_is_a_StripWolf_condition_for_series_and_books()
    {
        var json = SearchScope.Shelf("S1").ApplyTo(new SearchBody().FullText("wolf")).ToJson();
        foreach (var target in new[] { SearchTarget.Series, SearchTarget.Book })
        {
            var request = SearchRequestParser.Parse(System.Text.Encoding.UTF8.GetBytes(json), target);
            Assert.Equal(new StringCondition(SearchField.ShelfId, SearchOperator.Is, "S1"), Assert.Single(Assert.IsType<AllOfCondition>(request.Condition).Conditions));
            Assert.Throws<SearchRequestException>(() => SearchRequestParser.Parse(System.Text.Encoding.UTF8.GetBytes(json), target, komgaOnly: true));
        }
        var library = SearchRequestParser.Parse(System.Text.Encoding.UTF8.GetBytes(SearchScope.Library("L1").ApplyTo(new SearchBody()).ToJson()), SearchTarget.Book, komgaOnly: true);
        Assert.Equal(new StringCondition(SearchField.LibraryId, SearchOperator.Is, "L1"), Assert.Single(Assert.IsType<AllOfCondition>(library.Condition).Conditions));
    }
}
