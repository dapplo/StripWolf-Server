using StripWolf.Server.Client.Logic;
using StripWolf.Server.Contracts.Admin;

namespace StripWolf.Server.Tests.Client;

public class SeriesChoiceTests
{
    [Theory]
    [InlineData("", "Astérix|De avonturen van Kuifje|Lucky Luke|The Adventures of Lucky")]
    [InlineData("aste", "Astérix")]
    [InlineData("luc", "Lucky Luke|The Adventures of Lucky")]
    [InlineData("LUKE lu", "Lucky Luke")]
    [InlineData("kuif", "De avonturen van Kuifje")]
    [InlineData("zzz", "")]
    public void A_part_of_the_name_finds_the_series(string typed, string expected)
    {
        var series = new[] { "Astérix", "De avonturen van Kuifje", "Lucky Luke", "The Adventures of Lucky" }.Select(title => new BookMoveSeriesDto(title, title, title));
        Assert.Equal(expected, string.Join('|', SeriesChoice.Matching(series, typed).Select(entry => entry.Title)));
    }
}
