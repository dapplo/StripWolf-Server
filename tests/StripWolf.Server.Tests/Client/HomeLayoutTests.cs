using StripWolf.Server.Client.Logic;

namespace StripWolf.Server.Tests.Client;

/// <summary>Which rows the home page shows and their order, as stored in the browser</summary>
public class HomeLayoutTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nonsense,-,--,42")]
    public void Without_a_usable_choice_every_row_is_shown_in_the_default_order(string? stored)
    {
        var layout = HomeLayout.Parse(stored);
        Assert.True(layout.IsDefault);
        Assert.Equal(Enum.GetValues<HomeRow>(), layout.Shown);
    }

    [Fact]
    public void Hidden_rows_and_the_order_survive_storing()
    {
        var layout = HomeLayout.Default.With(HomeRow.RecentlyUpdatedSeries, false).Moved(HomeRow.OnDeck, -1);
        Assert.False(layout.IsDefault);
        Assert.Equal([HomeRow.OnDeck, HomeRow.KeepReading, HomeRow.WantToRead, HomeRow.RecentlyAddedBooks, HomeRow.RecentlyAddedSeries], layout.Shown);
        Assert.Equal("OnDeck,KeepReading,WantToRead,RecentlyAddedBooks,RecentlyAddedSeries,-RecentlyUpdatedSeries", layout.ToString());
        Assert.Equal(layout.Rows, HomeLayout.Parse(layout.ToString()).Rows);
    }

    [Fact]
    public void Rows_of_a_newer_version_are_shown_at_the_end_and_unknown_or_repeated_ones_left_out()
    {
        var layout = HomeLayout.Parse("RecentlyAddedSeries,-KeepReading,GoneRow,KeepReading");
        Assert.Equal(new HomeRowChoice(HomeRow.RecentlyAddedSeries, true), layout.Rows[0]);
        Assert.Equal(new HomeRowChoice(HomeRow.KeepReading, false), layout.Rows[1]);
        Assert.Equal([HomeRow.RecentlyAddedSeries, HomeRow.OnDeck, HomeRow.WantToRead, HomeRow.RecentlyAddedBooks, HomeRow.RecentlyUpdatedSeries], layout.Shown);
    }

    [Fact]
    public void A_row_moves_at_most_to_the_ends()
    {
        Assert.True(HomeLayout.Default.Moved(HomeRow.KeepReading, -1).IsDefault);
        Assert.Equal(HomeRow.KeepReading, HomeLayout.Default.Moved(HomeRow.KeepReading, 99).Rows[^1].Row);
    }
}
