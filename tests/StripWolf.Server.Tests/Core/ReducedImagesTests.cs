using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using StripWolf.Server.Application.Imaging;
using StripWolf.Server.Domain;
using StripWolf.Server.Imaging;

namespace StripWolf.Server.Tests.Core;

/// <summary>Pages with more pixels than are decoded whole (docs/architecture.md, "Very large pages")</summary>
public class ReducedImagesTests
{
    private const int Width = 203, Height = 150;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Colours (or greys) that change from pixel to pixel, with a flat part</summary>
    private static Image<Rgb24> Picture(int width = Width, int height = Height, bool grey = false)
    {
        var image = new Image<Rgb24>(width, height);
        image.ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                var row = rows.GetRowSpan(y);
                for (var x = 0; x < row.Length; x++)
                {
                    var value = (byte)(((x * 255) / width) ^ ((y * x) % 32));
                    row[x] = y > height * 0.8 ? new Rgb24(250, 250, 250) : grey ? new Rgb24(value, value, value) : new Rgb24(value, (byte)(y * 255 / height), (byte)(255 - value));
                }
            }
        });
        return image;
    }

    public static TheoryData<PngColorType, PngBitDepth> Kinds => new()
    {
        { PngColorType.Rgb, PngBitDepth.Bit8 }, { PngColorType.Rgb, PngBitDepth.Bit16 },
        { PngColorType.Grayscale, PngBitDepth.Bit1 }, { PngColorType.Grayscale, PngBitDepth.Bit2 }, { PngColorType.Grayscale, PngBitDepth.Bit4 },
        { PngColorType.Grayscale, PngBitDepth.Bit8 }, { PngColorType.Grayscale, PngBitDepth.Bit16 },
        { PngColorType.Palette, PngBitDepth.Bit1 }, { PngColorType.Palette, PngBitDepth.Bit4 }, { PngColorType.Palette, PngBitDepth.Bit8 },
    };

    [Theory]
    [MemberData(nameof(Kinds))]
    public void A_png_read_scaled_down_is_the_mean_of_what_imagesharp_decodes(PngColorType type, PngBitDepth depth)
    {
        foreach (var filter in new[] { PngFilterMethod.None, PngFilterMethod.Sub, PngFilterMethod.Up, PngFilterMethod.Average, PngFilterMethod.Paeth })
        {
            using var picture = Picture(grey: type == PngColorType.Grayscale);
            using var file = new MemoryStream();
            picture.SaveAsPng(file, new PngEncoder { ColorType = type, BitDepth = depth, FilterMethod = filter });
            using var whole = Image.Load<Rgb24>(file.ToArray());
            foreach (var divisor in new[] { 1, 2, 4, 8 })
            {
                file.Position = 0;
                using var read = ReducedPng.Decode(file, divisor, SixLabors.ImageSharp.Configuration.Default);
                Assert.NotNull(read);
                Assert.Equal(type == PngColorType.Grayscale, read is Image<L8>);
                using var reduced = read.CloneAs<Rgb24>();
                Assert.Equal((Width / divisor, Height / divisor), (reduced.Width, reduced.Height));
                for (var y = 0; y < reduced.Height; y += 3)
                {
                    for (var x = 0; x < reduced.Width; x++)
                    {
                        Assert.True(Math.Abs(Mean(whole, x, y, divisor) - reduced[x, y].R) <= 1, $"{filter} 1/{divisor} at {x},{y}");
                    }
                }
            }
        }

        static double Mean(Image<Rgb24> image, int x, int y, int divisor)
        {
            var sum = 0;
            for (var i = 0; i < divisor * divisor; i++)
            {
                sum += image[(x * divisor) + (i % divisor), (y * divisor) + (i / divisor)].R;
            }
            return (double)sum / (divisor * divisor);
        }
    }

    [Fact]
    public void Transparent_interlaced_and_damaged_pngs_are_not_read()
    {
        using var picture = Picture();
        using var transparent = new Image<Rgba32>(40, 40, new Rgba32(1, 2, 3, 90));
        foreach (var (image, encoder) in new (Image, PngEncoder)[]
        {
            (picture, new PngEncoder { ColorType = PngColorType.Rgb, InterlaceMethod = PngInterlaceMode.Adam7 }),
            (transparent, new PngEncoder { ColorType = PngColorType.RgbWithAlpha }),
            (transparent, new PngEncoder { ColorType = PngColorType.Palette }),
        })
        {
            using var file = new MemoryStream();
            image.SaveAsPng(file, encoder);
            file.Position = 0;
            Assert.Null(ReducedPng.Decode(file, 2, SixLabors.ImageSharp.Configuration.Default));
        }

        using var good = new MemoryStream();
        picture.SaveAsPng(good, new PngEncoder { ColorType = PngColorType.Rgb });
        var bytes = good.ToArray();
        Assert.Throws<InvalidDataException>(() => ReducedPng.Decode(new MemoryStream(bytes[..(bytes.Length / 2)]), 2, SixLabors.ImageSharp.Configuration.Default));
        var random = new Random(3);
        for (var i = 0; i < 300; i++)
        {
            // any outcome but another exception; not the size (bytes 16 to 23), which the caller has checked
            var broken = bytes.ToArray();
            broken[24 + random.Next((i % 2 == 0 ? 90 : broken.Length) - 24)] = (byte)random.Next(256);
            try
            {
                ReducedPng.Decode(new MemoryStream(broken), 2, SixLabors.ImageSharp.Configuration.Default)?.Dispose();
            }
            catch (InvalidDataException)
            {
            }
        }
    }

    private static byte[] Save(Image image, bool png, bool progressive = false)
    {
        using var file = new MemoryStream();
        image.Save(file, png ? new PngEncoder { ColorType = PngColorType.Rgb } : new JpegEncoder { Quality = 95, Progressive = progressive });
        return file.ToArray();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_page_above_the_pixel_limit_gets_a_cover(bool png)
    {
        using var picture = Picture(1200, 1800);
        var page = Save(picture, png);
        using var service = new ImageService(new ImageServiceOptions { MaxImagePixels = 1_000_000 });
        using var plenty = new ImageService();
        using MemoryStream cover = new(), expected = new();

        await service.CreateThumbnailAsync(new MemoryStream(page), cover, 200, 300, Token);
        await plenty.CreateThumbnailAsync(new MemoryStream(page), expected, 200, 300, Token);

        using Image<Rgb24> made = Image.Load<Rgb24>(cover.ToArray()), usual = Image.Load<Rgb24>(expected.ToArray());
        Assert.Equal((200, 300), (made.Width, made.Height));
        foreach (var (x, y) in new[] { (20, 280), (100, 100), (180, 40) })
        {
            Assert.InRange(Math.Abs(made[x, y].G - usual[x, y].G), 0, 12);
        }
        // more than four times the limit
        using var small = new ImageService(new ImageServiceOptions { MaxImagePixels = 500_000 });
        await Assert.ThrowsAsync<ImageTooLargeException>(() => small.CreateThumbnailAsync(new MemoryStream(page), new MemoryStream(), 200, 300, Token));
    }

    [Fact]
    public async Task A_progressive_jpeg_above_the_limit_is_refused()
    {
        // its decoder holds the whole picture, however small the result
        using var picture = Picture(1200, 1800);
        var page = Save(picture, png: false, progressive: true);
        using var service = new ImageService(new ImageServiceOptions { MaxImagePixels = 1_000_000 });
        await Assert.ThrowsAsync<ImageTooLargeException>(() => service.CreateThumbnailAsync(new MemoryStream(page), new MemoryStream(), 200, 300, Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_page_above_the_pixel_limit_gets_smaller(bool png)
    {
        using var picture = Picture(4200, 6600);
        var page = Save(picture, png);
        // the page has 27.7 megapixels, its half 6.9
        using var service = new ImageService(new ImageServiceOptions { MaxImagePixels = 7_000_000 });
        using var destination = new MemoryStream();

        Assert.Equal(new SmallerImage("image/jpeg", FromInks: false), service.WriteSmaller(new MemoryStream(page), destination, SmallerPages.Reduced));

        using var after = Image.Load<Rgb24>(destination.ToArray());
        Assert.Equal((1955, 3072), (after.Width, after.Height));
        picture.Mutate(context => context.Resize(1955, 3072));
        foreach (var (x, y) in new[] { (300, 3000), (900, 700), (1500, 2000) })
        {
            Assert.InRange(Math.Abs(after[x, y].G - picture[x, y].G), 0, 12);
        }
        // at its own size it would have to be decoded whole
        destination.SetLength(0);
        Assert.Null(service.WriteSmaller(new MemoryStream(page), destination, SmallerPages.Same));
        Assert.Equal(page, destination.ToArray());
    }

    [Fact]
    public void Black_and_white_palette_pages_above_the_limit_get_sixteen_greys()
    {
        using var picture = Image.Load<Rgb24>(CoreTestFiles.MangaPng(4200, 6600));
        using var file = new MemoryStream();
        picture.SaveAsPng(file, new PngEncoder { ColorType = PngColorType.Palette, BitDepth = PngBitDepth.Bit1, CompressionLevel = PngCompressionLevel.NoCompression });
        file.Position = 0;
        using var service = new ImageService(new ImageServiceOptions { MaxImagePixels = 7_000_000 });
        using var destination = new MemoryStream();

        Assert.Equal(new SmallerImage("image/png", FromInks: false), service.WriteSmaller(file, destination, SmallerPages.Reduced));
        Assert.Equal(PngBitDepth.Bit4, Image.Identify(destination.ToArray()).Metadata.GetPngMetadata().BitDepth);
    }
}
