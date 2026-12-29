using StripWolf.Server.Client.Logic;

namespace StripWolf.Server.Tests.Client;

/// <summary>Two books side by side: which pages stand next to each other</summary>
public class PageComparisonTests
{
    [Fact]
    public void Both_sides_turn_together_until_neither_has_a_page()
    {
        var at = PageComparison.Open(3, 5, 1, 0);
        Assert.Equal((1, 5), (at.First, at.Last));
        Assert.Equal((1, 1), (at.Turn(-1).Left, at.Turn(-1).Right));

        at = at.Turn(3);
        Assert.Equal((4, 4), (at.Left, at.Right));
        Assert.False(at.HasLeft);
        Assert.True(at.HasRight);
        Assert.Equal(5, at.Turn(10).Right);
    }

    [Fact]
    public void One_side_turned_alone_stays_shifted()
    {
        // the right scan starts with a scanner's page
        var at = PageComparison.Open(10, 11, 1, 0).TurnRight(1);
        Assert.Equal((1, 2), (at.Left, at.Right));
        Assert.Equal((5, 6), (at.Turn(4).Left, at.Turn(4).Right));
        // back at the start the right side's extra page can still be seen
        at = at.Turn(-1);
        Assert.Equal((0, 1), (at.Left, at.Right));
        Assert.False(at.HasLeft);

        var left = PageComparison.Open(10, 11, 4, 0).TurnLeft(-2);
        Assert.Equal((2, 4), (left.Left, left.Right));
        Assert.Equal((1, 4), (left.TurnLeft(-5).Left, left.TurnLeft(-5).Right));
    }

    [Fact]
    public void Swapping_keeps_the_pages()
    {
        var at = PageComparison.Open(10, 20, 3, 4).Swap();
        Assert.Equal((7, 3, 20, 10), (at.Left, at.Right, at.LeftCount, at.RightCount));
        Assert.Equal((3, 7), (at.Swap().Left, at.Swap().Right));
    }

    [Theory]
    [InlineData(0, 0, 1, 0)]
    [InlineData(int.MaxValue, 0, 8, 0)]
    [InlineData(int.MinValue, 2, -1, 2)]
    [InlineData(2, int.MaxValue, 2, 7)]
    [InlineData(2, int.MinValue, 2, -4)]
    public void An_address_that_does_not_fit_the_books_is_corrected(int page, int shift, int left, int corrected)
    {
        var at = PageComparison.Open(5, 8, page, shift);
        Assert.Equal((left, corrected), (at.Left, at.Shift));
        Assert.True(at.HasLeft || at.HasRight);
    }

    [Fact]
    public void Links()
    {
        Assert.Equal("compare/a/b", CompareLinks.Books("a", "b"));
        Assert.Equal("compare/a%2F/b?page=4&shift=-1", CompareLinks.Books("a/", "b", 4, -1));
        Assert.Equal("compare/original/a", CompareLinks.WithOriginal("a"));
        Assert.Equal("compare/original/a?page=3&copy=SMALLEST", CompareLinks.WithTrial("a", "SMALLEST", 3));
        Assert.True(CompareLinks.IsComparison(CompareLinks.Books("a", "b", 2)));
        Assert.False(CompareLinks.IsComparison("book/compare"));
        Assert.Equal("api/stripwolf/v1/books/a/pages/3?v=1-2&rendition=original", PageImages.Url("a", 3, "image/jpeg", version: "1-2", original: true));
    }
}
