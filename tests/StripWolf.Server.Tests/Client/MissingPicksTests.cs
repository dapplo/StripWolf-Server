using StripWolf.Server.Client.Logic;
using StripWolf.Server.Contracts.Admin;

namespace StripWolf.Server.Tests.Client;

/// <summary>What "Select all" ticks on the Missing books page, for all series and for one</summary>
public sealed class MissingPicksTests
{
    private static MissingFoundDto Book(string id, int number, string? state = null) => new("r1", id, number, "", id + ".cbz", 1, state, null);

    private static MissingSeriesDto Series(params MissingFoundDto[] found) => new("s1", "l1", "Bakelandt", 3, 1, 5, [3, 4], [], false, [.. found], null, null, false);

    [Fact]
    public void All_series_tick_the_best_copy_of_each_missing_number_only()
    {
        var series = Series(Book("three", 3), Book("three-copy", 3), Book("four", 4), Book("six", 6));

        Assert.Equal(["three", "four"], MissingPicks.Missing(series).Select(book => book.BookId));
    }

    [Fact]
    public void One_series_ticks_the_newer_books_too_but_no_second_copy()
    {
        var series = Series(Book("three", 3), Book("three-copy", 3), Book("four", 4), Book("six", 6), Book("six-copy", 6));

        Assert.Equal(["three", "four", "six"], MissingPicks.All(series).Select(book => book.BookId));
    }

    [Fact]
    public void Books_on_their_way_are_not_ticked_and_failed_ones_are()
    {
        var series = Series(Book("three", 3, RemoteImportStates.Downloaded), Book("three-copy", 3), Book("four", 4, RemoteImportStates.Failed), Book("six", 6, RemoteImportStates.Queued));

        Assert.Equal(["four"], MissingPicks.All(series).Select(book => book.BookId));
    }
}
