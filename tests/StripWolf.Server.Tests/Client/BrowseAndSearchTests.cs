using System.Text.Json;
using StripWolf.Server.Client.Logic;
using StripWolf.Server.Client.Services;
using StripWolf.Server.Domain.Search;
using StripWolf.Server.Endpoints.Search;

namespace StripWolf.Server.Tests.Client;

public class SearchBodyTests
{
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
    public void ToggleAddsRemovesAndDropsTheLetter()
    {
        var query = new BrowseQuery { Letter = "B" }.Toggle("genre", "Drama");
        Assert.Equal(["Drama"], query.Genres);
        Assert.Null(query.Letter);
        Assert.Empty(query.Toggle("genre", "Drama").Genres);
    }
}
