namespace StripWolf.Server.Tests.Core;

/// <summary>The 3D book rules shared with the StripWolf app (<see cref="BookCovers"/>)</summary>
public class BookCoversTests
{
    private static readonly BookPageShape Upright = new(2560, 3600);
    private static readonly BookPageShape Credit = new(1920, 1080);

    [Fact]
    public void The_back_cover_is_looked_for_behind_pages_a_scanner_added()
    {
        // Robin's Cyann 1: an airship after the back cover; the added page follows, in case it is the back cover after all
        Assert.Equal([3, 4], BookCovers.BackCoverCandidates([Upright, Upright, new(2560, 3585), Credit]));
        Assert.Equal([3, 4, 5], BookCovers.BackCoverCandidates([Upright, Upright, Upright, Credit, new(2048, 768)]));
        // the last page fits, or its size is unknown
        Assert.Equal([3], BookCovers.BackCoverCandidates([Upright, Upright, new(1500, 2200)]));
        Assert.Equal([3], BookCovers.BackCoverCandidates([Upright, Credit, new(null, null)]));
        // no page near the end has the front cover's shape: the front cover is the odd one
        Assert.Equal([4], BookCovers.BackCoverCandidates([new(5200, 3600), Upright, Upright, Upright]));
        Assert.Equal([6], BookCovers.BackCoverCandidates([Upright, Upright, Credit, Credit, Credit, Credit]));
        Assert.Equal([2], BookCovers.BackCoverCandidates([Upright, Credit]));
        Assert.Empty(BookCovers.BackCoverCandidates([Upright]));
        Assert.Empty(BookCovers.BackCoverCandidates([]));
    }

    [Fact]
    public void The_front_cover_is_the_first_page_a_reader_shows()
    {
        Assert.Equal(1, ComicInfoPages.CoverPage([null, null]));
        Assert.Equal(2, ComicInfoPages.CoverPage([null, null, null], new HashSet<int> { 1 }));
        Assert.Equal(4, ComicInfoPages.CoverPage(["Deleted", null, "Advertisement", "Story"], new HashSet<int> { 2 }));
        // somebody said which page is the front cover; nothing is shown at all
        Assert.Equal(1, ComicInfoPages.CoverPage(["FrontCover", null], new HashSet<int> { 1 }));
        Assert.Equal(1, ComicInfoPages.CoverPage([null, null], new HashSet<int> { 1, 2 }));
        // the back cover is compared with the real front cover (100 Bullets 6: a square scanner's page first)
        Assert.Equal([4], BookCovers.BackCoverCandidates([new(777, 777, Hidden: true), Upright, Upright, Upright]));
        Assert.Empty(BookCovers.BackCoverCandidates([new(777, 777, Hidden: true), Upright]));
    }

    [Theory] // sizes of real last pages, relative to a front cover of 2000 x 3000
    [InlineData(2200, 3000, true)] // a back cover scanned with its spine (F.C. De Kampioenen 31, Bakelandt 50)
    [InlineData(1780, 3000, true)] // a front cover scanned with its spine, the back without (LTB 61 and 139)
    [InlineData(3120, 3000, false)] // the picture across the spines of a series (LTB 568)
    [InlineData(220, 3000, false)] // the spine alone (Franquin Collectie 5)
    [InlineData(4000, 2900, false)] // a double page after the back cover (Lex)
    [InlineData(2000, 890, false)] // a scanner's picture made as wide as the pages
    [InlineData(2820, 3570, false)] // an upright credit page
    public void A_last_page_about_as_large_as_the_front_cover_stays_the_back_cover(int width, int height, bool stays)
    {
        BookPageShape front = new(2000, 3000);
        Assert.Equal(stays ? [4, 3] : [3, 4], BookCovers.BackCoverCandidates([front, front, front, new(width, height)]));
    }

    [Fact]
    public void Marked_pages_decide_the_back_cover()
    {
        Assert.Equal([2], BookCovers.BackCoverCandidates([Upright, Upright, Upright with { Types = "Advertisement" }]));
        Assert.Equal([2], BookCovers.BackCoverCandidates([Upright, Upright, Upright with { Hidden = true }]));
        Assert.Equal([3], BookCovers.BackCoverCandidates([Upright, Upright, Credit with { Types = "BackCover" }]));
        Assert.Equal([3], BookCovers.BackCoverCandidates([Upright, Upright, Upright with { Types = "Advertisement" }], skipAdvertisements: false));
        Assert.Equal([2, 4], BookCovers.BackCoverCandidates([Upright, Upright, Upright with { Types = "Advertisement" }, Credit]));
    }

    [Fact]
    public void The_barcode_pages_start_with_the_back_cover_found()
    {
        Assert.Equal([5, 6, 1, 2, 3], BarcodePages.Candidates([Upright, Upright, Upright, Upright, Upright, Credit]));
        Assert.Equal([3, 1, 2], BarcodePages.Candidates([Upright, Upright, Upright]));
        Assert.Equal([2, 3, 1], BarcodePages.Candidates([Upright, Upright, Credit]));
        Assert.Equal([1], BarcodePages.Candidates([Upright]));
        Assert.Empty(BarcodePages.Candidates([]));
    }

    [Fact]
    public void The_back_cover_is_the_last_BackCover_page_else_the_last_page_a_reader_shows()
    {
        Assert.Equal(2, BookCovers.BackCoverPage([null, "BackCover", null, "Deleted"]));
        Assert.Equal(3, BookCovers.BackCoverPage([null, null, null, "Deleted"]));
        Assert.Equal(2, BookCovers.BackCoverPage([null, null, "Deleted", null], new HashSet<int> { 4 }));
        Assert.Equal(3, BookCovers.BackCoverPage([null, null, "Story BackCover"]));
    }

    [Fact]
    public void An_advertisement_is_no_back_cover_when_they_are_skipped_unless_it_is_typed_as_the_back_too()
    {
        Assert.Equal(4, BookCovers.BackCoverPage([null, null, null, "Advertisement"]));
        Assert.Equal(4, BookCovers.BackCoverPage([null, null, null, "Advertisement"], null, skipAdvertisements: false));
        Assert.Equal(3, BookCovers.BackCoverPage([null, null, null, "Advertisement"], null, skipAdvertisements: true));
        Assert.Equal(2, BookCovers.BackCoverPage([null, null, null, "Advertisement"], new HashSet<int> { 3 }, skipAdvertisements: true));
        Assert.Equal(3, BookCovers.BackCoverPage([null, null, "BackCover Advertisement", null], null, skipAdvertisements: true));
        Assert.Null(BookCovers.BackCoverPage([null, "Advertisement"], null, skipAdvertisements: true));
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

    [Theory]
    [InlineData(360, 640, 0.75, 0.12)]
    [InlineData(1280, 800, 0.75, 0.02)]
    [InlineData(740, 360, 0.7, 0.12)]
    [InlineData(400, 400, 1.0, 0.06)]
    public void A_turning_book_sized_by_the_shares_stays_within_the_fill_at_every_angle(double spaceWidth, double spaceHeight, double aspect, double depth)
    {
        // the cover at rest as large as the shares allow, seen from ViewDistance book widths, turned all the way round
        var width = Math.Min(spaceWidth * BookCovers.TurnWidthShare(depth), spaceHeight * BookCovers.TurnHeightShare(depth) * aspect);
        var height = width / aspect;
        var distance = BookCovers.ViewDistance * width;
        double widest = 0, highest = 0;
        for (var angle = 0.0; angle < 360; angle += 0.5)
        {
            var (sin, cos) = Math.SinCos(angle * Math.PI / 180);
            foreach (var (x, z) in new[] { (-1.0, -1.0), (1.0, -1.0), (1.0, 1.0), (-1.0, 1.0) })
            {
                var (bx, bz) = (x * width / 2, z * depth * width / 2);
                var tx = bx * cos + bz * sin;
                var tz = -bx * sin + bz * cos;
                var scale = distance / (distance - tz);
                widest = Math.Max(widest, Math.Abs(tx * scale) * 2);
                highest = Math.Max(highest, height * scale);
            }
        }
        Assert.True(widest <= spaceWidth * BookCovers.TurnFill + 1e-6, $"{widest} wide in {spaceWidth}");
        Assert.True(highest <= spaceHeight * BookCovers.TurnFill + 1e-6, $"{highest} high in {spaceHeight}");
        // and not much smaller than that: the limiting side is nearly filled at some angle
        Assert.True(widest >= spaceWidth * BookCovers.TurnFill * 0.85 || highest >= spaceHeight * BookCovers.TurnFill * 0.95);
    }

    [Fact]
    public void A_thicker_book_is_sized_a_little_smaller()
    {
        Assert.True(BookCovers.TurnWidthShare(BookCovers.MaxDepth) < BookCovers.TurnWidthShare(BookCovers.MinDepth));
        Assert.True(BookCovers.TurnHeightShare(BookCovers.MaxDepth) < BookCovers.TurnHeightShare(BookCovers.MinDepth));
        Assert.InRange(BookCovers.TurnEnlargement(BookCovers.MaxDepth), 1.1, 1.2);
    }
}
