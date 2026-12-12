using System.Text;
using StripWolf.Server.Domain.Search;
using StripWolf.Server.Endpoints.Search;

namespace StripWolf.Server.Tests.Contracts;

public class SearchRequestParserTests
{
    private static SearchRequest Parse(string json, SearchTarget target = SearchTarget.Series) => SearchRequestParser.Parse(Encoding.UTF8.GetBytes(json), target);

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("""{"condition":null}""")]
    [InlineData("""{"fullTextSearch":"   "}""")]
    public void Empty_bodies_have_no_condition(string json)
    {
        var request = Parse(json);
        Assert.Null(request.Condition);
        Assert.Null(request.FullTextSearch);
    }

    [Fact]
    public void Client_bodies_parse()
    {
        var request = Parse("""
            {"condition":{"allOf":[{"libraryId":{"operator":"is","value":"0LIB1"}},{"anyOf":[{"title":{"operator":"beginsWith","value":"a"}},{"title":{"operator":"beginsWith","value":"b"}}]}]},
             "fullTextSearch":"wolf"}
            """);
        var all = Assert.IsType<AllOfCondition>(request.Condition);
        Assert.Equal(new StringCondition(SearchField.LibraryId, SearchOperator.Is, "0LIB1"), all.Conditions[0]);
        var any = Assert.IsType<AnyOfCondition>(all.Conditions[1]);
        Assert.Equal(2, any.Conditions.Count);
        Assert.Equal("wolf", request.FullTextSearch);
    }

    [Fact]
    public void Every_operator_family_parses()
    {
        var series = Parse("""
            {"condition":{"allOf":[
              {"deleted":{"operator":"isFalse"}},
              {"complete":{"operator":"isTrue"}},
              {"oneShot":{"operator":"isFalse"}},
              {"titleSort":{"operator":"doesNotEndWith","value":"x"}},
              {"releaseDate":{"operator":"after","dateTime":"2020-01-01T00:00:00Z"}},
              {"releaseDate":{"operator":"isInTheLast","duration":"P30D"}},
              {"releaseDate":{"operator":"isNull"}},
              {"tag":{"operator":"isNotNull"}},
              {"genre":{"operator":"is","value":"Comedy"}},
              {"sharingLabel":{"operator":"isNot","value":"kids"}},
              {"publisher":{"operator":"is","value":"Dapplo"}},
              {"language":{"operator":"isNot","value":"en"}},
              {"ageRating":{"operator":"greaterThan","value":12}},
              {"ageRating":{"operator":"isNull"}},
              {"readStatus":{"operator":"is","value":"in_progress"}},
              {"seriesStatus":{"operator":"is","value":"ENDED"}},
              {"collectionId":{"operator":"is","value":"C1"}},
              {"author":{"operator":"is","value":{"name":"Alice","role":"writer"}}},
              {"notableEntity":{"operator":"isNot","value":{"name":"Wolf"}}}
            ]}}
            """);
        var all = Assert.IsType<AllOfCondition>(series.Condition);
        Assert.Equal(19, all.Conditions.Count);
        Assert.Equal(new StringCondition(SearchField.ReadStatus, SearchOperator.Is, "IN_PROGRESS"), all.Conditions[14]);
        Assert.Equal(new DateCondition(SearchField.ReleaseDate, SearchOperator.IsInTheLast, null, TimeSpan.FromDays(30)), all.Conditions[5]);
        Assert.Equal(new NumericCondition(SearchField.AgeRating, SearchOperator.GreaterThan, 12), all.Conditions[12]);
        Assert.Equal(new AuthorCondition(SearchOperator.Is, "Alice", "writer"), all.Conditions[17]);

        var books = Parse("""
            {"condition":{"anyOf":[
              {"seriesId":{"operator":"is","value":"S1"}},
              {"readListId":{"operator":"isNot","value":"R1"}},
              {"numberSort":{"operator":"lessThan","value":2.5}},
              {"mediaStatus":{"operator":"is","value":"READY"}},
              {"mediaProfile":{"operator":"isNot","value":"PDF"}},
              {"poster":{"operator":"is","value":{"type":"generated","selected":true}}},
              {"title":{"operator":"contains","value":"wolf"}}
            ]}}
            """, SearchTarget.Book);
        var any = Assert.IsType<AnyOfCondition>(books.Condition);
        Assert.Equal(new PosterCondition(SearchOperator.Is, "GENERATED", true), any.Conditions[5]);
        Assert.Equal(new NumericCondition(SearchField.NumberSort, SearchOperator.LessThan, 2.5), any.Conditions[2]);
    }

    [Fact]
    public void Property_names_and_operators_are_case_insensitive_and_extra_operator_properties_ignored()
    {
        var request = Parse("""{"Condition":{"LibraryId":{"Operator":"IS","Value":"L","extra":1}}}""");
        Assert.Equal(new StringCondition(SearchField.LibraryId, SearchOperator.Is, "L"), request.Condition);
    }

    [Theory]
    [InlineData("""{"condition":{"bogus":{"operator":"is","value":"x"}}}""", "Unknown condition 'bogus'")]
    [InlineData("""{"condition":{"title":{"operator":"after","value":"x"}}}""", "not valid")]
    [InlineData("""{"condition":{"title":{"operator":"nope","value":"x"}}}""", "Unknown operator")]
    [InlineData("""{"condition":{"title":{"value":"x"}}}""", "operator is missing")]
    [InlineData("""{"condition":{"title":{"operator":"is"}}}""", "must be a string")]
    [InlineData("""{"condition":{"title":{"operator":"is","value":5}}}""", "must be a string")]
    [InlineData("""{"condition":{}}""", "empty condition")]
    [InlineData("""{"condition":{"title":{"operator":"is","value":"a"},"tag":{"operator":"isNull"}}}""", "exactly one property")]
    [InlineData("""{"condition":{"allOf":{"title":{"operator":"is","value":"a"}}}}""", "must be an array")]
    [InlineData("""{"condition":{"readStatus":{"operator":"is","value":"HALF"}}}""", "must be one of")]
    [InlineData("""{"condition":{"ageRating":{"operator":"is","value":1.5}}}""", "integer")]
    [InlineData("""{"condition":{"releaseDate":{"operator":"before","dateTime":"yesterday"}}}""", "ISO-8601")]
    [InlineData("""{"condition":{"releaseDate":{"operator":"isInTheLast","duration":"P1Y"}}}""", "duration")]
    [InlineData("""{"condition":{"seriesId":{"operator":"is","value":"S"}}}""", "not supported for series")]
    [InlineData("""{"condition":[]}""", "must be an object")]
    [InlineData("""[1]""", "must be a JSON object")]
    [InlineData("""{"condition":""", "Malformed JSON")]
    [InlineData("""{"fullTextSearch":5}""", "must be a string")]
    public void Invalid_requests_are_rejected_with_a_message(string json, string message)
    {
        var e = Assert.Throws<SearchRequestException>(() => Parse(json));
        Assert.Contains(message, e.Message);
    }

    [Fact]
    public void Book_only_and_series_only_fields_are_checked()
    {
        Assert.Throws<SearchRequestException>(() => Parse("""{"condition":{"genre":{"operator":"isNull"}}}""", SearchTarget.Book));
        Assert.Throws<SearchRequestException>(() => Parse("""{"condition":{"poster":{"operator":"is","value":{}}}}""", SearchTarget.Series));
    }

    [Fact]
    public void Depth_is_limited()
    {
        var json = new StringBuilder("{\"condition\":");
        for (var i = 0; i < SearchRequestParser.MaxDepth + 1; i++)
        {
            json.Append("{\"allOf\":[");
        }
        json.Append("{\"deleted\":{\"operator\":\"isFalse\"}}");
        for (var i = 0; i < SearchRequestParser.MaxDepth + 1; i++)
        {
            json.Append("]}");
        }
        json.Append('}');
        Assert.Throws<SearchRequestException>(() => Parse(json.ToString()));

        // a very deep document fails in the JSON reader, still as a SearchRequestException
        var deep = "{\"condition\":" + string.Concat(Enumerable.Repeat("{\"allOf\":[", 500)) + string.Concat(Enumerable.Repeat("]}", 500)) + "}";
        Assert.Throws<SearchRequestException>(() => Parse(deep));
    }

    [Fact]
    public void Node_count_and_string_length_are_limited()
    {
        var many = "{\"condition\":{\"anyOf\":[" + string.Join(",", Enumerable.Repeat("{\"deleted\":{\"operator\":\"isFalse\"}}", SearchRequestParser.MaxNodes + 1)) + "]}}";
        Assert.Contains("nodes", Assert.Throws<SearchRequestException>(() => Parse(many)).Message);
        var longValue = "{\"condition\":{\"title\":{\"operator\":\"is\",\"value\":\"" + new string('x', SearchRequestParser.MaxStringLength + 1) + "\"}}}";
        Assert.Contains("longer", Assert.Throws<SearchRequestException>(() => Parse(longValue)).Message);
        var longSearch = "{\"fullTextSearch\":\"" + new string('x', SearchRequestParser.MaxFullTextLength + 1) + "\"}";
        Assert.Throws<SearchRequestException>(() => Parse(longSearch));
    }

    [Theory]
    [InlineData("P30D", 30 * 86400)]
    [InlineData("PT12H", 12 * 3600)]
    [InlineData("pt1h30m", 5400)]
    [InlineData("P1DT1.5S", 86401.5)]
    [InlineData("-PT10S", -10)]
    public void Iso_durations(string text, double seconds)
    {
        Assert.True(SearchRequestParser.TryParseIsoDuration(text, out var duration));
        Assert.Equal(seconds, duration.TotalSeconds, 3);
    }

    [Theory]
    [InlineData("")]
    [InlineData("P")]
    [InlineData("30D")]
    [InlineData("P1H")]
    [InlineData("PT1D")]
    [InlineData("P1Y")]
    [InlineData("PTT1H")]
    public void Invalid_durations(string text)
    {
        Assert.False(SearchRequestParser.TryParseIsoDuration(text, out _));
    }

    [Fact]
    public void Duration_as_number_of_seconds()
    {
        var request = Parse("""{"condition":{"releaseDate":{"operator":"isNotInTheLast","duration":86400}}}""");
        Assert.Equal(TimeSpan.FromDays(1), Assert.IsType<DateCondition>(request.Condition).Duration);
    }
}
