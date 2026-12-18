namespace StripWolf.Server.Tests.Core;

/// <summary>The automatic front cover of wrap-around scans and the crop arithmetic (StripWolf.Formats.Images.CoverCrop)</summary>
public class CoverCropTests
{
    private static readonly (int?, int?)[] Upright = [(640, 1000), (640, 1000), (1280, 1000), (640, 1000)];

    [Fact]
    public void A_wrap_around_scan_keeps_a_page_wide_strip_at_its_front_edge()
    {
        var crop = CoverCrop.Automatic(1400, 1000, Upright, rightToLeft: false);
        Assert.NotNull(crop);
        // the median page (640 × 1000; the double page does not count) at the cover's height: 640 of 1400 pixels, at the right edge
        Assert.Equal(640.0 / 1400, crop.Width, 6);
        Assert.Equal(1 - 640.0 / 1400, crop.Left, 6);
        Assert.Equal((0.0, 1.0), (crop.Top, crop.Height));
        Assert.True(crop.IsValid);
        Assert.Equal((760, 0, 640, 1000), crop.ToPixels(1400, 1000));

        var manga = CoverCrop.Automatic(1400, 1000, Upright, rightToLeft: true)!;
        Assert.Equal(0, manga.Left);
        Assert.Equal((0, 0, 640, 1000), manga.ToPixels(1400, 1000));
    }

    [Theory]
    [InlineData(1100, 1000)] // not wide enough to be two pages
    [InlineData(700, 1000)] // upright
    [InlineData(null, 1000)] // size unknown
    public void Other_cover_pages_stay_whole(int? width, int? height) =>
        Assert.Null(CoverCrop.Automatic(width, height, Upright, rightToLeft: false));

    [Fact]
    public void Landscape_albums_and_books_without_known_pages_stay_whole()
    {
        Assert.Null(CoverCrop.Automatic(1400, 1000, [(1400, 1000), (1400, 1000)], rightToLeft: false));
        Assert.Null(CoverCrop.Automatic(1400, 1000, [(null, null)], rightToLeft: false));
        Assert.Null(CoverCrop.Automatic(1400, 1000, [], rightToLeft: false));
    }

    [Fact]
    public void Only_crops_inside_the_page_of_a_sensible_size_are_valid()
    {
        Assert.True(new CoverCrop(0.5, 0, 0.5, 1).IsValid);
        Assert.False(new CoverCrop(0.6, 0, 0.5, 1).IsValid);
        Assert.False(new CoverCrop(0, 0, 0.01, 1).IsValid);
        Assert.False(new CoverCrop(-0.1, 0, 0.5, 1).IsValid);
        Assert.False(new CoverCrop(double.NaN, 0, 0.5, 1).IsValid);
        Assert.True(new CoverCrop(0, 0, 1, 1).IsWholePage);
    }
}
