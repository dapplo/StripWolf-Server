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

    /// <summary>A 1000 × 500 brightness picture: back (dark), spine (light) from <paramref name="spineFrom"/> to
    /// <paramref name="spineTo"/>, front (middle grey) with a few edges of its own artwork that do not run the whole height</summary>
    private static byte[] Scan(int spineFrom, int spineTo)
    {
        const int width = 1000, height = 500;
        var pixels = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var value = x < spineFrom ? 40 : x < spineTo ? 230 : 120;
                // artwork on the front: a bright box in the upper third, right next to where the size rule puts the edge
                if (x is >= 560 and < 600 && y < height / 3)
                {
                    value = 250;
                }
                pixels[y * width + x] = (byte)value;
            }
        }
        return pixels;
    }

    [Fact]
    public void A_cover_wider_than_its_inner_pages_is_cut_at_the_spine_fold()
    {
        // the size rule thinks the front is 440 of 1000 pixels (an inner page), the scan's front is 470 (it was not trimmed)
        var guess = new CoverCrop(0.56, 0, 0.44, 1);
        var aligned = guess.AlignToFold(Scan(495, 530), 1000, 500);

        Assert.Equal(0.53, aligned.Left, 2);
        Assert.Equal(1, aligned.Left + aligned.Width, 6);
        Assert.Equal((0.0, 1.0), (aligned.Top, aligned.Height));
    }

    [Fact]
    public void A_right_to_left_cover_is_cut_at_the_fold_on_its_right()
    {
        // mirrored: front on the left up to 470, spine to 505, back after it
        var pixels = Scan(495, 530);
        var mirrored = new byte[pixels.Length];
        for (var y = 0; y < 500; y++)
        {
            for (var x = 0; x < 1000; x++)
            {
                mirrored[y * 1000 + x] = pixels[y * 1000 + 999 - x];
            }
        }
        var aligned = new CoverCrop(0, 0, 0.44, 1).AlignToFold(mirrored, 1000, 500);

        Assert.Equal(0, aligned.Left);
        Assert.Equal(0.47, aligned.Width, 2);
    }

    [Fact]
    public void Without_a_clear_fold_the_crop_stays()
    {
        var guess = new CoverCrop(0.56, 0, 0.44, 1);
        // an even picture: no edge at all
        Assert.Same(guess, guess.AlignToFold(new byte[1000 * 500], 1000, 500));
        // a crop that is not at an edge, or a picture too small or too short
        var middle = new CoverCrop(0.3, 0, 0.4, 1);
        Assert.Same(middle, middle.AlignToFold(Scan(495, 530), 1000, 500));
        Assert.Same(guess, guess.AlignToFold(Scan(495, 530), 1000, 10));
        Assert.Same(guess, guess.AlignToFold(new byte[10], 1000, 500));
    }
}
