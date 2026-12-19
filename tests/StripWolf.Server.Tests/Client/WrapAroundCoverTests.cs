using StripWolf.Server.Client.Logic;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Tests.Client;

/// <summary>A wrap-around cover scan split into front, spine and back for the 3D book (<see cref="WrapAroundCover"/>)</summary>
public class WrapAroundCoverTests
{
    // back 1000 + spine 40 + front 1000 pixels wide, 1400 high: the automatic crop takes the right 1000 pixels
    private static readonly PageDto Scan = new() { Number = 1, Width = 2040, Height = 1400, MediaType = "image/jpeg" };

    [Fact]
    public void The_back_is_the_other_edge_and_the_spine_lies_between()
    {
        var wrap = WrapAroundCover.From(Scan, new CoverCropDto(1040.0 / 2040, 0, 1000.0 / 2040, 1));

        Assert.NotNull(wrap);
        Assert.False(wrap.SpineOnRight);
        Assert.Equal(0, wrap.Back.Left, 9);
        Assert.Equal(1000.0 / 2040, wrap.Back.Width, 9);
        Assert.NotNull(wrap.Spine);
        Assert.Equal(1000.0 / 2040, wrap.Spine.Left, 9);
        Assert.Equal(40.0 / 2040, wrap.Spine.Width, 9);
        // the spine is 4 % of the front's width: the book is that thick
        Assert.Equal(0.04, wrap.Depth!.Value, 9);
        Assert.Equal("book-depth-40", BookCover3D.DepthClass(48, wrap));
        Assert.Equal("show-left", wrap.SideClasses);
    }

    [Fact]
    public void A_right_to_left_book_has_its_front_on_the_left_and_its_spine_on_the_right()
    {
        var wrap = WrapAroundCover.From(Scan, new CoverCropDto(0, 0, 1000.0 / 2040, 1));

        Assert.NotNull(wrap);
        Assert.True(wrap.SpineOnRight);
        Assert.Equal(1040.0 / 2040, wrap.Back.Left, 9);
        Assert.Equal(1000.0 / 2040, wrap.Spine!.Left, 9);
        Assert.Equal("rtl", wrap.SideClasses);
    }

    [Fact]
    public void A_crop_with_margins_is_mirrored_with_them()
    {
        var wrap = WrapAroundCover.From(Scan, new CoverCropDto(0.52, 0.02, 0.45, 0.96));

        Assert.NotNull(wrap);
        Assert.Equal(0.03, wrap.Back.Left, 9);
        Assert.Equal(0.02, wrap.Back.Top, 9);
        Assert.Equal(0.96, wrap.Back.Height, 9);
        Assert.Equal(0.48, wrap.Spine!.Left, 9);
        Assert.Equal(0.04, wrap.Spine.Width, 9);
    }

    [Fact]
    public void Halves_that_meet_or_a_wide_gap_have_no_spine()
    {
        var meeting = WrapAroundCover.From(Scan, new CoverCropDto(0.5, 0, 0.5, 1));
        Assert.NotNull(meeting);
        Assert.Null(meeting.Spine);
        Assert.Null(meeting.Depth);
        Assert.Equal("", meeting.SideClasses);
        Assert.Equal(BookCover3D.DepthClass(48), BookCover3D.DepthClass(48, meeting));

        var small = WrapAroundCover.From(Scan, new CoverCropDto(0.7, 0, 0.3, 1));
        Assert.NotNull(small);
        Assert.Null(small.Spine);

        var rightToLeft = WrapAroundCover.From(Scan, new CoverCropDto(0, 0, 0.5, 1));
        Assert.Equal("rtl show-left", rightToLeft!.SideClasses);
    }

    [Fact]
    public void Other_pages_are_no_wrap_around()
    {
        // upright, barely wide, sizes unknown, no crop, a crop across the middle
        Assert.Null(WrapAroundCover.From(new PageDto { Width = 1000, Height = 1400 }, new CoverCropDto(0.5, 0, 0.5, 1)));
        Assert.Null(WrapAroundCover.From(new PageDto { Width = 1500, Height = 1400 }, new CoverCropDto(0.5, 0, 0.5, 1)));
        Assert.Null(WrapAroundCover.From(new PageDto(), new CoverCropDto(0.5, 0, 0.5, 1)));
        Assert.Null(WrapAroundCover.From(Scan, null));
        Assert.Null(WrapAroundCover.From(null, new CoverCropDto(0.5, 0, 0.5, 1)));
        Assert.Null(WrapAroundCover.From(Scan, new CoverCropDto(0.3, 0, 0.5, 1)));
        Assert.Null(WrapAroundCover.From(Scan, new CoverCropDto(double.NaN, 0, 0.5, 1)));
    }

    [Fact]
    public void A_spine_thicker_or_thinner_than_any_book_keeps_the_limits()
    {
        Assert.Equal("book-depth-120", BookCover3D.DepthClassFor(0.2));
        Assert.Equal("book-depth-20", BookCover3D.DepthClassFor(0.001));
        Assert.Equal("book-depth-20", BookCover3D.DepthClassFor(double.NaN));
    }
}
