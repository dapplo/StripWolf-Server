using StripWolf.Formats.Images;

namespace StripWolf.Server.Tests.Core;

/// <summary>The 3D book rules shared with the StripWolf app (<see cref="BookCovers"/>)</summary>
public class BookCoversTests
{
    [Fact]
    public void The_back_cover_is_the_last_BackCover_page_else_the_last_page_a_reader_shows()
    {
        Assert.Equal(2, BookCovers.BackCoverPage([null, "BackCover", null, "Deleted"]));
        Assert.Equal(3, BookCovers.BackCoverPage([null, null, null, "Deleted"]));
        Assert.Equal(2, BookCovers.BackCoverPage([null, null, "Deleted", null], new HashSet<int> { 4 }));
        Assert.Equal(3, BookCovers.BackCoverPage([null, null, "Story BackCover"]));
    }

    [Fact]
    public void There_is_no_back_cover_without_another_page()
    {
        Assert.Null(BookCovers.BackCoverPage([]));
        Assert.Null(BookCovers.BackCoverPage([null]));
        Assert.Null(BookCovers.BackCoverPage([null, "Deleted"]));
        Assert.Null(BookCovers.BackCoverPage([null, null, "FrontCover"], new HashSet<int> { 1, 2 }));
    }

    [Fact]
    public void More_pages_make_a_thicker_book_within_the_limits()
    {
        Assert.True(BookCovers.Depth(48) < BookCovers.Depth(200));
        Assert.Equal(BookCovers.MinDepth, BookCovers.Depth(1));
        Assert.Equal(BookCovers.MaxDepth, BookCovers.Depth(5000));
        Assert.Equal(BookCovers.Depth(BookCovers.UnknownPages), BookCovers.Depth(0));
        Assert.Equal(BookCovers.MinDepth, BookCovers.ClampDepth(double.NaN));
    }

    [Fact]
    public void A_wrap_around_splits_into_front_spine_and_back()
    {
        var parts = BookCovers.SplitWrapAround(4573, 3067, new CoverCrop(0.535, 0, 0.465, 1))!;
        Assert.False(parts.SpineOnRight);
        Assert.Equal(0, parts.Back.Left, 9);
        Assert.Equal(0.465, parts.Back.Width, 9);
        Assert.Equal(0.465, parts.Spine!.Left, 9);
        Assert.Equal(0.07, parts.Spine.Width, 9);
        Assert.Equal(0.07 / 0.465, parts.Depth!.Value, 9);
    }

    [Fact]
    public void A_right_to_left_wrap_around_has_its_spine_on_the_right()
    {
        var parts = BookCovers.SplitWrapAround(4573, 3067, new CoverCrop(0, 0, 0.465, 1))!;
        Assert.True(parts.SpineOnRight);
        Assert.Equal(0.535, parts.Back.Left, 9);
    }

    [Fact]
    public void Only_a_wide_page_with_a_front_in_one_half_is_a_wrap_around()
    {
        Assert.Null(BookCovers.SplitWrapAround(1920, 2524, new CoverCrop(0.5, 0, 0.5, 1)));
        Assert.Null(BookCovers.SplitWrapAround(4573, 3067, new CoverCrop(0.3, 0, 0.5, 1)));
        Assert.Null(BookCovers.SplitWrapAround(4573, 3067, null));
        Assert.Null(BookCovers.SplitWrapAround(0, 0, new CoverCrop(0.5, 0, 0.5, 1)));
        Assert.Null(BookCovers.SplitWrapAround(4573, 3067, new CoverCrop(0.6, 0, 0.3, 1))!.Spine);
    }
}
