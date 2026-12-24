using StripWolf.Server.Client.Services;

namespace StripWolf.Server.Tests.Client;

/// <summary>"Find in catalogue" says how many books were found and how many the series still misses, without the ambiguous word "issue"</summary>
public class CatalogueSummaryTextTests
{
    [Theory]
    [InlineData(11, 11, 11, 0, true, "All 11 of your books were found in the catalogue. The series has 11 books, so none are missing.")]
    [InlineData(9, 9, 11, 2, true, "All 9 of your books were found in the catalogue. The series has 11 books; you are missing 2.")]
    [InlineData(9, 10, 11, 2, true, "Found in the catalogue: 9 of your 10 books. The series has 11 books; you are missing 2.")]
    [InlineData(11, 12, 11, 0, true, "Found in the catalogue: 11 of your 12 books. The series has 11 books, so none are missing.")]
    [InlineData(0, 3, 11, 11, true, "None of your books were found in the catalogue. The series has 11 books; you are missing 11.")]
    [InlineData(1, 1, 1, 0, true, "Your book was found in the catalogue. The series has 1 book, so none are missing.")]
    [InlineData(5, 11, 5, 0, false, "Found in the catalogue: 5 of your 11 books.")]
    public void The_summary_says_what_was_found_and_what_is_missing(int found, int books, int inSeries, int missing, bool complete, string expected) =>
        Assert.Equal(expected, Text.FindInCatalogueSummary(found, books, inSeries, missing, complete));
}
