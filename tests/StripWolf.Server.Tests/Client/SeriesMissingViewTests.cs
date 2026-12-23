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
    public void The_catalogue_names_only_what_the_gaps_do_not()
    {
        var data = Data([3], [], Catalogue(DateTime.UnixEpoch, "3", "11", "12"));
        Assert.Equal(["11", "12"], SeriesMissingView.OnlyInCatalogue(data));
        Assert.False(SeriesMissingView.IsChanging(data));
        Assert.True(SeriesMissingView.IsChanging(Data([3], [], Catalogue(null))));
        Assert.True(SeriesMissingView.IsChanging(Data([3], [], checking: true)));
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
        Assert.Equal("admin/libraries?tab=missing-books&series=a%26b", LibraryTabs.MissingBooksOf("a&b"));
}
