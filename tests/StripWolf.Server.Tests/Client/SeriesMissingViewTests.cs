using StripWolf.Server.Client.Logic;
using StripWolf.Server.Contracts.Admin;

namespace StripWolf.Server.Tests.Client;

/// <summary>The "Missing books" part of a series page (docs/missing-books.md, "On the series page")</summary>
public class SeriesMissingViewTests
{
    private static MissingFoundDto Book(string remote, int number, string? state = null) =>
        new(remote, $"{remote}{number}", number, "", $"{number}.cbz", 1, state, null);

    private static SeriesMissingDto Data(List<int> missing, List<MissingFoundDto> found, CatalogueMissingDto? catalogue = null, bool checking = false) =>
        new(false, [], new MissingSeriesDto("s", "l", "Series", 5, 1, 10, missing, [], false, found, null, null, checking), catalogue,
            [new MissingRemoteDto("a", "Friend", null), new MissingRemoteDto("b", "Other", null)]);

    private static CatalogueMissingDto Catalogue(DateTime? date, params string[] numbers) =>
        new("METRON", "1", "Series", 2016, date, 20, [.. numbers.Select(number => new CatalogueMissingIssueDto(number, null))], []);

    [Fact]
    public void Numbers_that_follow_each_other_become_a_range()
    {
        Assert.Equal(["3", "7–12", "20", "21"], NumberRanges.Parts([3, 7, 8, 9, 10, 11, 12, 20, 21]));
        Assert.Equal(["1–3", "3.MU", "4", "½"], NumberRanges.Parts(["1", "2", "3", "3.MU", "4", "½"]));
        Assert.Empty(NumberRanges.Parts(Array.Empty<int>()));
    }

    [Fact]
    public void Every_remote_offers_its_numbers_once_without_those_on_their_way()
    {
        var data = Data([3, 4, 5], [Book("a", 3), Book("a", 3), Book("b", 3), Book("a", 4, RemoteImportStates.Queued), Book("b", 4), Book("a", 5, RemoteImportStates.Failed), Book("a", 11)]);
        var offers = SeriesMissingView.Offers(data);
        Assert.Equal(["Friend", "Other"], offers.Select(offer => offer.RemoteName));
        Assert.Equal([3, 5], offers[0].Missing);
        Assert.Equal([11], offers[0].Newer);
        Assert.Equal([3], offers[1].Missing);
        Assert.Equal([4], SeriesMissingView.OnTheirWay(data));
        Assert.True(SeriesMissingView.IsChanging(data));
    }

    [Fact]
    public void The_libraries_of_a_remote_are_named_apart()
    {
        var offers = SeriesMissingView.Offers(Data([3, 4], [Book("a", 3) with { RemoteLibrary = "Dutch" }, Book("a", 4) with { RemoteLibrary = "Albums" }, Book("a", 11) with { RemoteLibrary = "Dutch" }]));
        Assert.Equal([("Friend", "Albums"), ("Friend", "Dutch")], offers.Select(offer => (offer.RemoteName, offer.Library)));
        Assert.Equal([3], offers[1].Missing);
        Assert.Equal([11], offers[1].Newer);
    }

    [Fact]
    public void The_catalogue_names_only_what_the_gaps_do_not()
    {
        var data = Data([3], [], Catalogue(DateTime.UnixEpoch, "3", "11", "12"));
        Assert.Equal(["11", "12"], SeriesMissingView.OnlyInCatalogue(data));
        Assert.False(SeriesMissingView.IsChanging(data));
        Assert.True(SeriesMissingView.IsChanging(Data([3], [], Catalogue(null))));
        Assert.True(SeriesMissingView.IsChanging(Data([3], [], checking: true)));
    }

    [Fact]
    public void The_line_of_the_series_says_whether_it_was_checked_and_what_is_missing()
    {
        // gaps, what the catalogue has more and a newer book on a remote server, each number once and in order
        var data = Data([3], [Book("a", 3), Book("a", 13)], Catalogue(DateTime.UnixEpoch, "3", "11", "12", "11.5"));
        var summary = SeriesMissingView.Summarize(data);
        Assert.Equal((SeriesMissingState.Missing, true), (summary.State, summary.InCatalogue));
        Assert.Equal(["3", "11", "12", "13", "11.5"], summary.Numbers);
        Assert.Equal("#3, #11–13, #11.5", SeriesMissingView.Short(summary.Numbers));
        Assert.Equal("#1, #3, #5, #7, #9, #11, …", SeriesMissingView.Short(["1", "3", "5", "7", "9", "11", "13"]));

        Assert.False(SeriesMissingView.Summarize(Data([3], [])).InCatalogue);
        Assert.Equal(SeriesMissingState.Unchecked, SeriesMissingView.Summarize(Data([], [])).State);
        Assert.Equal(SeriesMissingState.Checking, SeriesMissingView.Summarize(Data([], [], Catalogue(null))).State);
        Assert.Equal(SeriesMissingState.Nothing, SeriesMissingView.Summarize(Data([], [], Catalogue(DateTime.UnixEpoch))).State);
        Assert.Equal(SeriesMissingState.Complete, SeriesMissingView.Summarize(Data([3], []) with { Complete = true }).State);
    }

    [Fact]
    public void A_series_without_a_run_of_numbers_or_a_catalogue_shows_nothing()
    {
        Assert.False(SeriesMissingView.HasContent(new SeriesMissingDto(false, [], null, null, [])));
        Assert.True(SeriesMissingView.HasContent(new SeriesMissingDto(true, [], null, null, [])));
        Assert.Empty(SeriesMissingView.Offers(new SeriesMissingDto(false, [], null, null, [])));
    }

    [Fact]
    public void The_link_opens_the_missing_books_of_the_series() =>
        Assert.Equal("admin/libraries/lib?tab=missing-books&series=a%26b", LibraryTabs.MissingBooksOf("a&b", "lib"));

    [Theory]
    [InlineData(LibraryTabs.MissingBooks, "lib", "s", "admin/libraries/lib?tab=missing-books&series=s")]
    [InlineData(LibraryTabs.MissingBooks, "", "s", "admin/libraries?tab=missing-books&series=s")]
    [InlineData(LibraryTabs.MissingBooks, "lib", null, "admin/libraries/lib?tab=missing-books")]
    [InlineData(LibraryTabs.Duplicates, "lib", "s", "admin/libraries/lib?tab=duplicates")]
    public void An_earlier_address_keeps_its_series(string view, string library, string? series, string expected) =>
        Assert.Equal(expected, LibraryTabs.Link(view, library, series));
}
