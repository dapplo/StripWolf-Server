using StripWolf.Server.Client.Logic;
using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Tests.Client;

public class SeriesBooksTests
{
    [Fact]
    public void Rows_become_the_books_the_cards_show()
    {
        var list = new SeriesBookListDto("S1", [
            new SeriesBookRowDto("B1", "1", 1, "One", 24, "READY", new DateOnly(2020, 3, 15), 24, true, false, "T1"),
            new SeriesBookRowDto("B2", "2", 2, "Two", 30, "READY", null, 5, false, false, null),
            new SeriesBookRowDto("B3", "2.5", 2.5f, "Gone", 0, "ERROR", null, null, false, true, null),
        ]);
        var books = SeriesBooks.ToBooks(list);

        Assert.Equal(["B1", "B2", "B3"], books.Select(b => b.Id));
        Assert.All(books, b => Assert.Equal("S1", b.SeriesId));
        Assert.Equal("One", books[0].Metadata.Title);
        Assert.Equal("1", books[0].Metadata.Number);
        Assert.Equal(new DateOnly(2020, 3, 15), books[0].Metadata.ReleaseDate);
        Assert.Equal(24, books[0].Media.PagesCount);
        Assert.True(books[0].ReadProgress!.Completed);
        Assert.Equal(5, books[1].ReadProgress!.Page);
        Assert.False(books[1].ReadProgress!.Completed);
        Assert.Null(books[2].ReadProgress);
        Assert.True(books[2].Deleted);
        Assert.Equal("ERROR", books[2].Media.Status);
        Assert.Equal(2.5f, books[2].Metadata.NumberSort);
    }

    [Theory]
    [InlineData(10, 0, 10)]
    [InlineData(250, 0, SeriesBooks.FirstRender)]
    [InlineData(250, 180, 180)]
    [InlineData(150, 180, 150)]
    public void A_long_series_is_rendered_in_steps(int total, int shownBefore, int expected)
    {
        Assert.Equal(expected, SeriesBooks.Shown(total, shownBefore));
    }
}
