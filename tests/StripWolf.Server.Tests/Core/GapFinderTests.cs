using StripWolf.Server.Application.MissingBooks;
using StripWolf.Server.Domain;

namespace StripWolf.Server.Tests.Core;

/// <summary>Which numbers of a series are missing (docs/missing-books.md)</summary>
public sealed class GapFinderTests
{
    [Theory]
    [InlineData("7", 7)]
    [InlineData("007", 7)]
    [InlineData("7.0", 7)]
    [InlineData("24a", 24)]
    [InlineData("7.5", null)]
    [InlineData("0", null)]
    [InlineData("½", null)]
    [InlineData("S06", null)]
    [InlineData("20160", null)]
    [InlineData("99999999999", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void A_number_takes_a_place(string? number, int? place) => Assert.Equal(place, GapFinder.Place(number));

    [Theory]
    // gaps between 1 and the highest number, also before the first book
    [InlineData("1,2,4,7", 1, 7, "3,5,6")]
    [InlineData("2,3,4", 1, 4, "1")]
    [InlineData("1,2,3", 1, 3, "")]
    // the same number twice (an edition, two files) counts once; a number in between and 0 say nothing
    [InlineData("0,1,1,2,2a,2.5,4", 1, 4, "3")]
    // a run that starts later in the series
    [InlineData("161,162,165,166,167", 161, 167, "163,164")]
    public void Gaps_lie_between_the_begin_and_the_highest_number(string numbers, int first, int last, string missing)
    {
        var gaps = GapFinder.Find(numbers.Split(','));
        Assert.NotNull(gaps);
        Assert.Equal((first, last, missing), (gaps.First, gaps.Last, string.Join(',', gaps.Missing)));
    }

    [Theory]
    [InlineData("1,2,703")]
    [InlineData("9,102,45")]
    [InlineData("5")]
    [InlineData("S01,S02")]
    [InlineData("")]
    public void A_reading_order_or_a_single_book_has_no_gaps(string numbers) => Assert.Null(GapFinder.Find(numbers.Split(',')));

    [Fact]
    public void Newer_books_follow_the_last_one_without_a_jump()
    {
        Assert.Equal([41, 42, 45], GapFinder.Following(40, [100, 45, 41, 42, 12]).Order());
        Assert.Empty(GapFinder.Following(14, [100]));
    }

    [Theory]
    [InlineData("Duistere Steden, De", "De Duistere Steden")]
    [InlineData("Alain Chevallier (ic) 1-7", "Alain Chevallier")]
    [InlineData("The Walking Dead", "Walking Dead")]
    public void Series_names_match_without_articles_and_tags(string a, string b)
    {
        Assert.Equal(MissingBooksService.SeriesKey(a), MissingBooksService.SeriesKey(b));
        Assert.Equal(MissingBooksService.SearchName(a), MissingBooksService.SearchName(b));
    }

    [Fact]
    public void An_article_alone_or_another_series_stays()
    {
        Assert.Equal("De", MissingBooksService.SearchName("De"));
        Assert.Equal("Tom & Jerry", MissingBooksService.SearchName("Tom & Jerry"));
        Assert.NotEqual(MissingBooksService.SeriesKey("Suske en Wiske"), MissingBooksService.SeriesKey("Suske en Wiske Weekblad"));
    }
}
