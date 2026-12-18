using System.Globalization;
using StripWolf.Server.Client.Logic;

namespace StripWolf.Server.Tests.Client;

/// <summary>The thickness of the book page's 3D book (<see cref="BookCover3D"/>)</summary>
public class BookCover3DTests
{
    [Fact]
    public void More_pages_make_a_thicker_book_within_the_limits()
    {
        Assert.True(BookCover3D.Depth(48) < BookCover3D.Depth(200));
        Assert.Equal(BookCover3D.MinDepth, BookCover3D.Depth(1));
        Assert.Equal(BookCover3D.MaxDepth, BookCover3D.Depth(5000));
    }

    [Fact]
    public void A_book_without_a_page_count_is_as_thick_as_an_album()
    {
        Assert.Equal(BookCover3D.Depth(BookCover3D.UnknownPages), BookCover3D.Depth(0));
    }

    [Fact]
    public void The_style_uses_a_decimal_point_in_every_culture()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            Assert.Equal("--book-depth: 0.0255", BookCover3D.DepthStyle(48));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }
}
