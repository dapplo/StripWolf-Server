using StripWolf.Server.Domain.Lookup;
using StripWolf.Formats.Catalogues;

namespace StripWolf.Server.Tests.Core;

/// <summary>Which of a book's ISBNs the lookup takes (docs/isbn-lookup.md, "Several ISBNs")</summary>
public class IsbnChoicesTests
{
    private static readonly BookRecord Thin = new() { Source = "GOOGLEBOOKS", Title = "Episode 1" };

    private static readonly BookRecord Rich = new()
    {
        Source = "DNB", Title = "Episode 1", Series = "Bellatrix", Number = "1", Publisher = "Splitter", Language = "de",
        Authors = [new BookRecordAuthor("Leo", "writer")],
    };

    [Fact]
    public void The_fitting_record_with_the_most_values_wins_ties_go_to_the_first()
    {
        Assert.Equal(1, IsbnChoices.Best([Thin, Rich], "1"));
        Assert.Equal(0, IsbnChoices.Best([Rich, Rich], "1"));
        Assert.Equal(1, IsbnChoices.Best([null, Thin], "1"));
        Assert.Null(IsbnChoices.Best([null, null], "1"));
    }

    [Fact]
    public void Another_volume_does_not_fit()
    {
        Assert.Equal(0, IsbnChoices.Best([Thin, Rich], "2"));
        Assert.Null(IsbnChoices.Best([Rich], "02.5"));
        Assert.True(IsbnChoices.Fits(Rich, "01"));
        Assert.True(IsbnChoices.Fits(Rich, ""));
        Assert.True(IsbnChoices.Fits(Thin, "7"));
        Assert.True(IsbnChoices.Fits(Rich with { Number = "1a" }, "01A"));
    }
}
