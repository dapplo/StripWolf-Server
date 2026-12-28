using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using SixLabors.ImageSharp.PixelFormats;
using StripWolf.Server.Application.Imaging;
using StripWolf.Server.Domain;
using StripWolf.Server.Imaging;
using StripWolf.Server.Application.Threading;

namespace StripWolf.Server.Tests.Core;

public class ImageServiceTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Mosaic_is_a_2x2_jpeg_with_empty_cells_for_bad_images()
    {
        using var service = new ImageService();
        using var destination = new MemoryStream();
        byte[][] sources = [CoreTestFiles.Png(300, 400, new Rgba32(255, 0, 0)), [1, 2, 3], CoreTestFiles.Jpeg(400, 300, new Rgba32(0, 0, 255)), CoreTestFiles.Png(30, 40, new Rgba32(0, 255, 0)), CoreTestFiles.Png(10, 10)];

        var result = await service.CreateMosaicAsync(sources, destination, 212, 300, Token);

        Assert.Equal(new ImageDetails(212, 300, "image/jpeg"), result);
        destination.Position = 0;
        using var image = Image.Load<Rgba32>(destination);
        Assert.Equal((212, 300), (image.Width, image.Height));
        Assert.True(image[20, 20].R > 200 && image[20, 20].G < 60, "top left is the red image");
        Assert.True(image[150, 20].R < 40 && image[150, 20].B < 40 && image[150, 20].G < 40, "top right stays black");
        Assert.True(image[20, 160].B > 200, "bottom left is the blue image");
        Assert.True(image[110, 160].G > 200, "bottom right is the green image");
        // sources of any size are scaled into their 106 × 150 cell, not cropped: 300 × 400 becomes 106 × 141, 400 × 300 becomes 106 × 80
        Assert.True(image[20, 146].R < 40, "below the scaled red image is black");
        Assert.True(image[20, 240].B < 40, "below the scaled blue image is black");
    }

    [Fact]
    public void An_oversized_jpeg_becomes_smaller_at_the_same_resolution_and_anything_else_is_copied()
    {
        using var service = new ImageService();
        (bool Smaller, byte[] Written) Write(byte[] bytes)
        {
            using var source = new MemoryStream(bytes);
            using var destination = new MemoryStream();
            var smaller = service.WriteSmaller(source, destination, SmallerPages.Same) is { MediaType: "image/jpeg" };
            return (smaller, destination.ToArray());
        }

        var oversized = CoreTestFiles.OversizedJpeg(400, 600);
        var (smaller, written) = Write(oversized);
        Assert.True(smaller);
        Assert.InRange(written.Length, 1, oversized.Length / 2);
        using (Image<Rgb24> before = Image.Load<Rgb24>(oversized), after = Image.Load<Rgb24>(written))
        {
            Assert.Equal(before.Size, after.Size);
            for (var at = 50; at < 400; at += 50)
            {
                Assert.InRange(Math.Abs(before[at, at].R - after[at, at].R), 0, 12);
                Assert.InRange(Math.Abs(before[at, at].B - after[at, at].B), 0, 12);
            }
        }

        // written again there is nothing left to gain: no second loss
        var again = Write(written);
        Assert.False(again.Smaller);
        Assert.Equal(written, again.Written);
        foreach (var other in new[] { CoreTestFiles.Png(40, 60), [1, 2, 3], oversized[..200] })
        {
            Assert.Equal((false, other.Length), (Write(other).Smaller, Write(other).Written.Length));
        }
    }

    [Theory]
    [InlineData(false, false, "image/png")] // dots and lines: 16 greys
    [InlineData(true, false, "image/jpeg")] // a soft shade would show steps
    [InlineData(false, true, "image/jpeg")] // a small part in colour stays in colour
    public void A_very_large_page_gets_less_resolution_and_the_format_that_suits_it(bool shaded, bool accent, string expected)
    {
        using var service = new ImageService();
        var page = CoreTestFiles.MangaPng(2880, 4608, shaded, accent);
        using var source = new MemoryStream(page);
        using var destination = new MemoryStream();

        Assert.Equal(new SmallerImage(expected, FromInks: false), service.WriteSmaller(source, destination, SmallerPages.Reduced));

        var written = destination.ToArray();
        Assert.True(written.Length < page.Length);
        using Image<Rgb24> before = Image.Load<Rgb24>(page), after = Image.Load<Rgb24>(written);
        Assert.Equal((1920, 3072), (after.Width, after.Height));
        if (expected == "image/png")
        {
            Assert.Equal((PngColorType.Grayscale, PngBitDepth.Bit4), (after.Metadata.GetPngMetadata().ColorType, after.Metadata.GetPngMetadata().BitDepth));
            // the middle of a dot (the original's 1448, 4488) and the paper between four of them
            Assert.InRange(after[965, 2992].R, 0, 34);
            Assert.InRange(after[960, 10].R, 238, 255);
        }
        if (accent)
        {
            Assert.InRange(after[60, 60].R - after[60, 60].G, 150, 255);
        }
        if (shaded)
        {
            Assert.InRange(Math.Abs(after[400, 600].R - before[600, 900].R), 0, 4);
        }
    }

    [Fact]
    public void A_page_that_cannot_be_written_again_faithfully_stays_as_it_is()
    {
        using var service = new ImageService();
        using var strip = new Image<Rgb24>(800, 9000, new Rgb24(200, 30, 30));
        using var transparent = new Image<Rgba32>(2880, 4608, new Rgba32(200, 30, 30, 120));
        foreach (var (image, encoder) in new (Image, SixLabors.ImageSharp.Formats.IImageEncoder)[]
        {
            (transparent, new PngEncoder { CompressionLevel = PngCompressionLevel.NoCompression }),
        })
        {
            using var source = new MemoryStream();
            image.Save(source, encoder);
            source.Position = 0;
            using var destination = new MemoryStream();
            Assert.Null(service.WriteSmaller(source, destination, SmallerPages.Reduced));
            Assert.Equal(source.ToArray(), destination.ToArray());
        }
        // a long strip is read at its width: it keeps its size
        Assert.Null(StripWolf.Server.Application.Imaging.SmallerPageSize.Of(strip.Width, strip.Height, SmallerPages.Reduced));
    }

    [Theory]
    [InlineData(JpegColorType.Cmyk, false)]
    [InlineData(JpegColorType.Ycck, false)]
    [InlineData(JpegColorType.Cmyk, true)]
    [InlineData(JpegColorType.Ycck, true)]
    public void A_page_in_printing_inks_gets_screen_colours(JpegColorType type, bool profiled)
    {
        using var service = new ImageService();
        using var page = new Image<Rgb24>(1440, 1080, new Rgb24(200, 30, 30));
        page.ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                // red, and blue on the right
                rows.GetRowSpan(y)[720..].Fill(new Rgb24(40, 60, (byte)(180 + (y % 5))));
            }
        });
        var turned = new ExifProfile();
        turned.SetValue(ExifTag.Orientation, (ushort)6);
        page.Metadata.ExifProfile = turned;
        page.Metadata.IccProfile = profiled ? new IccProfile(PrintPictureTests.CmykProfile()) : null;
        using var source = new MemoryStream();
        page.SaveAsJpeg(source, new JpegEncoder { Quality = 100, ColorType = type });
        source.Position = 0;
        using var destination = new MemoryStream();

        Assert.Equal(new SmallerImage("image/jpeg", FromInks: true), service.WriteSmaller(source, destination, SmallerPages.Same));

        using var after = Image.Load<Rgb24>(destination.ToArray());
        Assert.Equal(JpegColorType.YCbCrRatio420, after.Metadata.GetJpegMetadata().ColorType);
        // the profile of the inks would be wrong for screen colours; the page stays turned
        Assert.Null(after.Metadata.IccProfile);
        Assert.True(after.Metadata.ExifProfile!.TryGetValue(ExifTag.Orientation, out var orientation));
        Assert.Equal(6, orientation.Value);
        var (red, blue) = (after[300, 500], after[1100, 500]);
        // with a profile: what Little CMS makes of the same inks
        Rgb24 expectedRed = profiled ? new(142, 92, 67) : new(200, 30, 30), expectedBlue = profiled ? new(71, 66, 89) : new(40, 60, 182);
        Assert.True(Distance(red, expectedRed) <= 5, $"{red}");
        Assert.True(Distance(blue, expectedBlue) <= 5, $"{blue}");

        static int Distance(Rgb24 a, Rgb24 b) => Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));
    }

    [Theory]
    [InlineData(3840, 5513, 2140, 3072)]
    [InlineData(7680, 5513, 4280, 3072)] // a double page
    [InlineData(10115, 14450, 2150, 3072)]
    [InlineData(4000, 40000, 1920, 19200)] // a strip keeps a width that can be read
    [InlineData(2039, 3067, null, null)]
    [InlineData(2560, 3612, null, null)] // hardly larger
    [InlineData(0, 0, null, null)]
    public void Only_a_page_far_larger_than_a_scan_is_scaled_down(int width, int height, int? newWidth, int? newHeight)
    {
        (int, int)? expected = newWidth is { } w && newHeight is { } h ? (w, h) : null;
        Assert.Equal(expected, StripWolf.Server.Application.Imaging.SmallerPageSize.Of(width, height, SmallerPages.Reduced));
    }

    [Theory]
    [InlineData(2013, 3081, 1411, 2160)] // an ordinary scan
    [InlineData(8283, 12733, 1405, 2160)]
    [InlineData(4026, 3081, 2823, 2160)] // a double page
    [InlineData(4000, 40000, 1280, 12800)] // a strip keeps a width that can be read
    [InlineData(1600, 2460, null, null)] // hardly larger
    public void The_smallest_pages_are_as_high_as_a_4k_screen(int width, int height, int? newWidth, int? newHeight)
    {
        (int, int)? expected = newWidth is { } w && newHeight is { } h ? (w, h) : null;
        Assert.Equal(expected, StripWolf.Server.Application.Imaging.SmallerPageSize.Of(width, height, SmallerPages.Smallest));
    }

    [Theory]
    [InlineData(1200, 1800, 200, 300)]
    [InlineData(1800, 1200, 300, 200)]
    [InlineData(100, 50, 100, 50)] // never upscaled
    public async Task Thumbnail_fits_the_box_as_jpeg(int width, int height, int expectedWidth, int expectedHeight)
    {
        using var service = new ImageService();
        using var source = new MemoryStream(CoreTestFiles.Png(width, height));
        using var destination = new MemoryStream();

        var result = await service.CreateThumbnailAsync(source, destination, 300, 300, Token);

        Assert.Equal(new ImageDetails(expectedWidth, expectedHeight, "image/jpeg"), result);
        destination.Position = 0;
        var info = Image.Identify(destination);
        Assert.Equal("image/jpeg", info.Metadata.DecodedImageFormat?.DefaultMimeType);
        Assert.Equal((expectedWidth, expectedHeight), (info.Width, info.Height));
    }

    [Theory]
    [InlineData(1200, 1800, false, 200, 300)] // tall
    [InlineData(1800, 1200, false, 300, 200)] // wide
    [InlineData(1000, 1000, false, 300, 300)] // square
    [InlineData(1988, 3056, true, 196, 300)]
    [InlineData(3056, 1988, true, 300, 196)]
    [InlineData(1600, 1600, true, 300, 300)]
    public async Task Thumbnail_is_fitted_never_cropped_or_padded(int width, int height, bool jpeg, int expectedWidth, int expectedHeight)
    {
        // A source with a coloured band along each edge: red top, green bottom, blue left, yellow right, grey inside.
        // Cropping would lose a band, padding would add a white or black border outside the bands.
        var band = Math.Max(width, height) / 20;
        using var sourceImage = new Image<Rgba32>(width, height, new Rgba32(128, 128, 128));
        sourceImage.ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                var row = rows.GetRowSpan(y);
                for (var x = 0; x < row.Length; x++)
                {
                    row[x] = y < band ? new Rgba32(255, 0, 0)
                        : y >= height - band ? new Rgba32(0, 255, 0)
                        : x < band ? new Rgba32(0, 0, 255)
                        : x >= width - band ? new Rgba32(255, 255, 0)
                        : row[x];
                }
            }
        });
        using var encoded = new MemoryStream();
        if (jpeg)
        {
            sourceImage.Save(encoded, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = 90 });
        }
        else
        {
            sourceImage.Save(encoded, new SixLabors.ImageSharp.Formats.Png.PngEncoder());
        }
        encoded.Position = 0;
        using var service = new ImageService();
        using var destination = new MemoryStream();

        var result = await service.CreateThumbnailAsync(encoded, destination, 300, 300, Token);

        Assert.Equal(new ImageDetails(expectedWidth, expectedHeight, "image/jpeg"), result);
        destination.Position = 0;
        using var image = Image.Load<Rgba32>(destination);
        Assert.Equal((expectedWidth, expectedHeight), (image.Width, image.Height));
        // Same aspect ratio as the source (within one pixel of rounding)
        Assert.True(Math.Abs((double)image.Width / image.Height - (double)width / height) * image.Height <= 1.5);
        static bool Near(Rgba32 pixel, int r, int g, int b) => Math.Abs(pixel.R - r) < 60 && Math.Abs(pixel.G - g) < 60 && Math.Abs(pixel.B - b) < 60;
        int midX = image.Width / 2, midY = image.Height / 2;
        Assert.True(Near(image[midX, 1], 255, 0, 0), $"top band kept: {image[midX, 1]}");
        Assert.True(Near(image[midX, image.Height - 2], 0, 255, 0), $"bottom band kept: {image[midX, image.Height - 2]}");
        Assert.True(Near(image[1, midY], 0, 0, 255), $"left band kept: {image[1, midY]}");
        Assert.True(Near(image[image.Width - 2, midY], 255, 255, 0), $"right band kept: {image[image.Width - 2, midY]}");
        Assert.True(Near(image[midX, midY], 128, 128, 128), "centre is the page");
    }

    [Theory]
    [InlineData(1988, 3056, 196, 300)] // decoded at 1/8 scale (249x382, rounded up), then resized: 196 instead of 195.2
    [InlineData(3056, 1988, 300, 196)]
    [InlineData(2600, 4000, 195, 300)] // decoded at 1/8 scale (325x500), then resized
    [InlineData(500, 700, 214, 300)] // decoded at full size
    public async Task Thumbnail_of_a_jpeg_keeps_size_and_colour(int width, int height, int expectedWidth, int expectedHeight)
    {
        using var service = new ImageService();
        using var source = new NonSeekableStream(CoreTestFiles.Jpeg(width, height, new Rgba32(200, 40, 40)));
        using var destination = new MemoryStream();

        var result = await service.CreateThumbnailAsync(source, destination, 300, 300, Token);

        Assert.Equal(new ImageDetails(expectedWidth, expectedHeight, "image/jpeg"), result);
        destination.Position = 0;
        using var image = Image.Load<Rgba32>(destination);
        Assert.Equal((expectedWidth, expectedHeight), (image.Width, image.Height));
        var pixel = image[expectedWidth / 2, expectedHeight / 2];
        Assert.True(Math.Abs(pixel.R - 200) < 12 && Math.Abs(pixel.G - 40) < 12 && Math.Abs(pixel.B - 40) < 12, pixel.ToString());
    }

    [Theory]
    [InlineData(1988, 3056, 300, 400, 262, 401)] // upright: 260x400
    [InlineData(2600, 4000, 300, 400, 261, 401)]
    [InlineData(3056, 1988, 300, 400, 401, 262)] // landscape: 300x195 upright, but 400x260 when EXIF turns it into a portrait
    [InlineData(400, 300, 300, 400, 401, 301)] // turned it fills the box at full size
    [InlineData(200, 100, 300, 400, 201, 101)] // never larger than the page
    [InlineData(1988, 3056, 300, 300, 197, 301)] // the default 300 x 300 box: 195x300
    [InlineData(3056, 1988, 300, 300, 301, 197)]
    public void Jpeg_decode_target_covers_the_box_upright_and_turned(int width, int height, int boxWidth, int boxHeight, int expectedWidth, int expectedHeight)
    {
        var target = ImageService.JpegTarget(new ImageDetails(width, height, "image/jpeg"), boxWidth, boxHeight);

        Assert.Equal((expectedWidth, expectedHeight), (target.Width, target.Height));
    }

    [Fact]
    public async Task Thumbnail_applies_the_exif_orientation_and_leaves_exif_and_xmp_out()
    {
        // a portrait page stored landscape with orientation 6 (turn 90° clockwise), plus a 40 KB XMP packet as editors write them
        byte[] source;
        using (var page = new Image<Rgba32>(1200, 800, new Rgba32(200, 40, 40)))
        {
            var exif = new SixLabors.ImageSharp.Metadata.Profiles.Exif.ExifProfile();
            exif.SetValue(SixLabors.ImageSharp.Metadata.Profiles.Exif.ExifTag.Orientation, (ushort)6);
            page.Metadata.ExifProfile = exif;
            page.Metadata.XmpProfile = new SixLabors.ImageSharp.Metadata.Profiles.Xmp.XmpProfile(System.Text.Encoding.UTF8.GetBytes(
                "<?xpacket begin=\"\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?><x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><!--" + new string('x', 40_000) + "--></x:xmpmeta><?xpacket end=\"w\"?>"));
            using var stream = new MemoryStream();
            page.Save(stream, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = 80 });
            source = stream.ToArray();
        }
        using var service = new ImageService();
        using var destination = new MemoryStream();

        var result = await service.CreateThumbnailAsync(new MemoryStream(source), destination, 300, 300, Token);

        Assert.Equal((200, 300), (result.Width, result.Height));
        Assert.True(destination.Length < 20_000, $"{destination.Length} bytes");
        destination.Position = 0;
        var info = Image.Identify(destination);
        Assert.Null(info.Metadata.ExifProfile);
        Assert.Null(info.Metadata.XmpProfile);
    }

    [Fact]
    public async Task Thumbnail_flattens_transparency_on_white_from_a_non_seekable_stream()
    {
        using var service = new ImageService();
        using var source = new NonSeekableStream(CoreTestFiles.Png(20, 20, new Rgba32(0, 0, 0, 0)));
        using var destination = new MemoryStream();

        await service.CreateThumbnailAsync(source, destination, 300, 400, Token);

        destination.Position = 0;
        using var image = Image.Load<Rgba32>(destination);
        var pixel = image[10, 10];
        Assert.True(pixel.R > 245 && pixel.G > 245 && pixel.B > 245, pixel.ToString());
    }

    [Theory]
    [InlineData(ImageTargetFormat.Jpeg, "image/jpeg")]
    [InlineData(ImageTargetFormat.Png, "image/png")]
    [InlineData(ImageTargetFormat.Webp, "image/webp")]
    public async Task Converts(ImageTargetFormat target, string mediaType)
    {
        using var service = new ImageService();
        using var source = new MemoryStream(CoreTestFiles.Jpeg(40, 30));
        using var destination = new MemoryStream();

        var result = await service.ConvertAsync(source, destination, target, Token);

        Assert.Equal(new ImageDetails(40, 30, mediaType), result);
        Assert.Equal(new ImageDetails(40, 30, mediaType), service.Identify(new MemoryStream(destination.ToArray())));
    }

    [Fact]
    public async Task A_jpeg_converted_to_png_keeps_every_pixel_and_has_no_alpha_channel()
    {
        using var service = new ImageService();
        var jpeg = CoreTestFiles.Jpeg(300, 200, new Rgba32(30, 160, 90));
        using var output = new MemoryStream();

        await service.ConvertAsync(new MemoryStream(jpeg), output, ImageTargetFormat.Png, Token);

        output.Position = 0;
        var info = Image.Identify(output);
        Assert.Equal(SixLabors.ImageSharp.Formats.Png.PngColorType.Rgb, info.Metadata.GetPngMetadata().ColorType);
        output.Position = 0;
        using var png = Image.Load<Rgb24>(output);
        using var original = Image.Load<Rgb24>(jpeg);
        for (var y = 0; y < png.Height; y += 7)
        {
            for (var x = 0; x < png.Width; x += 7)
            {
                Assert.Equal(original[x, y], png[x, y]);
            }
        }
    }

    [Fact]
    public async Task Transparency_converted_to_jpeg_is_flattened_on_white()
    {
        using var service = new ImageService();
        using var output = new MemoryStream();

        await service.ConvertAsync(new MemoryStream(CoreTestFiles.Png(20, 20, new Rgba32(0, 0, 0, 0))), output, ImageTargetFormat.Jpeg, Token);

        output.Position = 0;
        using var image = Image.Load<Rgba32>(output);
        Assert.True(image[10, 10].R > 245 && image[10, 10].G > 245 && image[10, 10].B > 245, image[10, 10].ToString());
    }

    [Fact]
    public async Task Refuses_images_with_too_many_pixels_before_decoding()
    {
        using var service = new ImageService(new ImageServiceOptions { MaxImagePixels = 1_000_000 });
        var bomb = CoreTestFiles.PngHeaderOnly(50_000, 50_000);

        Assert.Equal(new ImageDetails(50_000, 50_000, "image/png"), ImageService.Identify(bomb));
        await Assert.ThrowsAsync<ImageTooLargeException>(() => service.CreateThumbnailAsync(new MemoryStream(bomb), Stream.Null, 300, 400, Token));
        await Assert.ThrowsAsync<ImageTooLargeException>(() => service.ConvertAsync(new MemoryStream(bomb), Stream.Null, ImageTargetFormat.Png, Token));
    }

    [Fact]
    public async Task Refuses_oversized_sources_and_non_images()
    {
        using var service = new ImageService(new ImageServiceOptions { MaxSourceBytes = 100 });
        await Assert.ThrowsAsync<ImageTooLargeException>(() => service.ConvertAsync(new NonSeekableStream(CoreTestFiles.Jpeg(50, 50)), Stream.Null, ImageTargetFormat.Png, Token));

        using var lenient = new ImageService();
        await Assert.ThrowsAsync<InvalidDataException>(() => lenient.ConvertAsync(new MemoryStream("not an image"u8.ToArray()), Stream.Null, ImageTargetFormat.Png, Token));
        Assert.Null(lenient.Identify(new MemoryStream("nope"u8.ToArray())));
    }

    [Fact]
    public async Task Limits_concurrent_work()
    {
        using var service = new ImageService(new ImageServiceOptions { MaxConcurrency = 1 });
        var gate = new BlockingStream(CoreTestFiles.Jpeg(10, 10));
        var first = service.ConvertAsync(gate, Stream.Null, ImageTargetFormat.Png, Token, WorkPriority.Background);
        await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);

        // The only background slot is busy: more background work waits and can be cancelled while waiting
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ConvertAsync(new MemoryStream(CoreTestFiles.Jpeg(4, 4)), Stream.Null,
            ImageTargetFormat.Png, cancel.Token, WorkPriority.Background));

        // a request takes the slot reserved for requests and does not wait for the background work
        await service.ConvertAsync(new MemoryStream(CoreTestFiles.Jpeg(4, 4)), Stream.Null, ImageTargetFormat.Png, Token)
            .WaitAsync(TimeSpan.FromSeconds(10), Token);

        // the reserved slot is busy too: a second request waits
        var second = new BlockingStream(CoreTestFiles.Jpeg(10, 10));
        var blocked = service.ConvertAsync(second, Stream.Null, ImageTargetFormat.Png, Token);
        await second.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
        using var cancel2 = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ConvertAsync(new MemoryStream(CoreTestFiles.Jpeg(4, 4)), Stream.Null,
            ImageTargetFormat.Png, cancel2.Token));

        gate.Release.SetResult();
        second.Release.SetResult();
        await first;
        await blocked;
        await service.ConvertAsync(new MemoryStream(CoreTestFiles.Jpeg(4, 4)), Stream.Null, ImageTargetFormat.Png, Token, WorkPriority.Background);
    }

    [Fact]
    public async Task Releases_pooled_memory_when_idle()
    {
        using var service = new ImageService(new ImageServiceOptions { ReleaseRetainedResourcesAfter = TimeSpan.FromMilliseconds(10) });
        await service.ConvertAsync(new MemoryStream(CoreTestFiles.Jpeg(400, 400)), Stream.Null, ImageTargetFormat.Png, Token);
        await Task.Delay(100, Token);
        service.ReleaseRetainedResources();
    }

    private sealed class NonSeekableStream(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
    }

    /// <summary>A non-seekable source whose first read blocks until released.</summary>
    private sealed class BlockingStream(byte[] data) : MemoryStream(data)
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override bool CanSeek => false;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await Release.Task.ConfigureAwait(false);
            return await base.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
    }
}
