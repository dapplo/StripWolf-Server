using System.Runtime.InteropServices;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace StripWolf.Server.Imaging;

/// <summary>
/// Thumbnails, format conversion and identification of page images with ImageSharp.
/// <para>
/// Guards: every image is identified (header only) before it is decoded, and refused with an
/// <see cref="ImageTooLargeException"/> when it has more than <see cref="ImageServiceOptions.MaxImagePixels"/> pixels or the
/// source has more than <see cref="ImageServiceOptions.MaxSourceBytes"/> bytes. Decoding/encoding is limited to
/// <see cref="ImageServiceOptions.MaxConcurrency"/> background operations at a time plus one slot only interactive callers may use;
/// waiting interactive callers go first (<see cref="PriorityGate"/>), the others wait (cancellable). Background decoding runs on
/// <see cref="ImageServiceOptions.BackgroundScheduler"/> when set.
/// Only the first frame of animated images is decoded.
/// </para>
/// <para>
/// Memory: the service has its own ImageSharp configuration whose buffer pool is capped at
/// <see cref="ImageServiceOptions.MemoryPoolMegabytes"/>, and the pool is released after
/// <see cref="ImageServiceOptions.ReleaseRetainedResourcesAfter"/> without work (not after every image, which would
/// throw the pool away in the middle of a burst such as a library scan). Sources that cannot seek and encoded results are buffered in
/// <see cref="PooledBufferStream"/>s (64 KiB blocks from the shared array pool), never in growing arrays on the large object heap.
/// JPEGs, which have no transparency, are decoded as 24-bit RGB; other formats as RGBA and flattened onto white where the target
/// has no alpha.
/// </para>
/// Thread-safe; meant to be a singleton.
/// </summary>
public sealed class ImageService : IImageProcessor, IDisposable
{
    private const string JpegMediaType = "image/jpeg";

    private readonly ImageServiceOptions _options;
    private readonly Configuration _configuration;
    private readonly PriorityGate _workers;
    private readonly Timer _releaseTimer;
    private readonly PrintPictures _printPictures;
    private int _active;
    private bool _disposed;

    /// <summary>Creates the service.</summary>
    public ImageService(ImageServiceOptions? options = null)
    {
        _options = options ?? new ImageServiceOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(_options.MaxConcurrency, 1, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThan(_options.MaxImagePixels, 1, nameof(options));
        _configuration = ImageSharpConfigurations.Create(_options.MemoryPoolMegabytes);
        _printPictures = new PrintPictures(_configuration, _options.MaxImagePixels);
        _workers = _options.BackgroundConcurrency is { } concurrency ? new PriorityGate(concurrency, reservedSlots: 1) : new PriorityGate(_options.MaxConcurrency, reservedSlots: 1);
        _releaseTimer = new Timer(_ => ReleaseIfIdle(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>The settings in use.</summary>
    public ImageServiceOptions Options => _options;

    /// <summary>Encoded images larger than this are refused</summary>
    public long MaxSourceBytes => _options.MaxSourceBytes;

    /// <summary>
    /// Creates a cover thumbnail exactly like the StripWolf client: EXIF auto-orient, scaled with Lanczos3 to fit into
    /// <paramref name="maxWidth"/> × <paramref name="maxHeight"/> (keeping the aspect ratio, never upscaling), flattened on
    /// white and written as JPEG (quality <see cref="ImageServiceOptions.ThumbnailJpegQuality"/>).
    /// </summary>
    /// <returns>The size of the written thumbnail and its media type (<c>image/jpeg</c>).</returns>
    /// <exception cref="ImageTooLargeException">The image exceeds the pixel or byte limit.</exception>
    /// <exception cref="InvalidDataException">The source is not an image ImageSharp can decode.</exception>
    public async Task<ImageDetails> CreateThumbnailAsync(Stream source, Stream destination, int maxWidth, int maxHeight, CancellationToken cancellationToken = default,
        WorkPriority priority = WorkPriority.Interactive, CoverCrop? crop = null, bool alignCropToFold = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxWidth, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxHeight, 1);

        if (crop is { IsWholePage: true })
        {
            crop = null;
        }
        return await RunAsync(source, destination, priority, cancellationToken, (input, info, output) =>
        {
            // A crop is decoded large enough that the part still fills the box: the box grows by the part's share of the image
            var (boxWidth, boxHeight) = crop is null ? (maxWidth, maxHeight) : CropBox(maxWidth, maxHeight, crop);

            // Let the decoder scale down while decoding (JPEG uses a scaled IDCT) instead of decoding a 4000x6000 scan
            // (~96 MB as Rgba32) and resizing afterwards. A square box, so an EXIF rotation can't make it too small.
            var maxSide = Math.Max(boxWidth, boxHeight);
            var decoderOptions = new DecoderOptions
            {
                Configuration = _configuration,
                MaxFrames = 1,
                TargetSize = info.Width > maxSide || info.Height > maxSide ? new Size(maxSide, maxSide) : null,
            };

            // A JPEG is decoded with the scaled IDCT alone (1/2, 1/4 or 1/8 of its size) and then resized with Lanczos3 below:
            // about half the work of ImageSharp's default, which decodes at the next larger scale and resamples inside the decoder
            // before our own resize. The target is the smallest size of the page's aspect ratio that still fills the box, upright or
            // turned by its EXIF orientation, so a large scan can take the cheaper 1/8 scale.
            // A JPEG has no transparency: decoded as RGB (a quarter less memory than RGBA), nothing to flatten
            if (info.MediaType == JpegMediaType)
            {
                using var rgb = decoderOptions.TargetSize is not null
                    ? JpegDecoder.Instance.Decode<Rgb24>(new JpegDecoderOptions
                    {
                        GeneralOptions = new DecoderOptions { Configuration = _configuration, MaxFrames = 1, TargetSize = JpegTarget(info, boxWidth, boxHeight) },
                        ResizeMode = JpegDecoderResizeMode.IdctOnly,
                    }, input)
                    : Image.Load<Rgb24>(decoderOptions, input);
                return SaveThumbnail(rgb, output, maxWidth, maxHeight, flatten: false, crop, alignCropToFold);
            }
            using var image = Image.Load<Rgba32>(decoderOptions, input);
            return SaveThumbnail(image, output, maxWidth, maxHeight, flatten: true, crop, alignCropToFold);
        }).ConfigureAwait(false);
    }

    /// <summary>Orients, fits into the box (Lanczos3, never larger), flattens onto white when asked and writes the JPEG</summary>
    private ImageDetails SaveThumbnail<TPixel>(Image<TPixel> image, Stream output, int maxWidth, int maxHeight, bool flatten, CoverCrop? crop = null,
        bool alignCropToFold = false)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        image.Mutate(context => context.AutoOrient());
        if (crop is not null && alignCropToFold)
        {
            // the page is decoded only as large as the crop's box needs (a few hundred pixels): its brightness is a small copy
            using var luminance = image.CloneAs<L8>();
            var pixels = new byte[luminance.Width * luminance.Height];
            luminance.CopyPixelDataTo(pixels);
            crop = crop.AlignToFold(pixels, luminance.Width, luminance.Height);
        }
        image.Mutate(context =>
        {
            if (crop is not null && context.GetCurrentSize() is var oriented)
            {
                var (x, y, width, height) = crop.ToPixels(oriented.Width, oriented.Height);
                context.Crop(new Rectangle(x, y, width, height));
            }
            if (context.GetCurrentSize() is var size && (size.Width > maxWidth || size.Height > maxHeight))
            {
                context.Resize(new ResizeOptions { Mode = ResizeMode.Max, Size = new Size(maxWidth, maxHeight), Sampler = KnownResamplers.Lanczos3 });
            }
            if (flatten)
            {
                context.BackgroundColor(Color.White);
            }
        });
        // The orientation is applied; EXIF, XMP and IPTC (camera data, editing history: often tens of KB in a scan) would only bloat
        // a 12 KB cover. The ICC profile stays, so colours of a page in another colour space are kept.
        image.Metadata.ExifProfile = null;
        image.Metadata.XmpProfile = null;
        image.Metadata.IptcProfile = null;
        image.Save(output, new JpegEncoder { Quality = _options.ThumbnailJpegQuality });
        return new ImageDetails(image.Width, image.Height, "image/jpeg", crop);
    }

    /// <summary>
    /// Converts an image to JPEG, PNG or WebP (for pages a browser cannot show, e.g. TIFF). The orientation is kept as stored
    /// (the EXIF orientation travels with the metadata); for JPEG transparency is flattened onto white.
    /// </summary>
    /// <returns>The size of the written image and its media type.</returns>
    /// <exception cref="ImageTooLargeException">The image exceeds the pixel or byte limit.</exception>
    /// <exception cref="InvalidDataException">The source is not an image ImageSharp can decode.</exception>
    public async Task<ImageDetails> ConvertAsync(Stream source, Stream destination, ImageTargetFormat target, CancellationToken cancellationToken = default,
        WorkPriority priority = WorkPriority.Interactive)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);

        ArgumentOutOfRangeException.ThrowIfGreaterThan((int)target, (int)ImageTargetFormat.Webp, nameof(target));
        return await RunAsync(source, destination, priority, cancellationToken, (input, info, output) =>
        {
            var decoderOptions = new DecoderOptions { Configuration = _configuration, MaxFrames = 1 };
            // A JPEG has no alpha: RGB is a quarter less memory, the PNG gets no alpha channel and nothing needs flattening
            return info.MediaType == JpegMediaType
                ? Encode(Image.Load<Rgb24>(decoderOptions, input), target, output, flatten: false)
                : Encode(Image.Load<Rgba32>(decoderOptions, input), target, output, flatten: target == ImageTargetFormat.Jpeg);
        }).ConfigureAwait(false);
    }

    private ImageDetails Encode<TPixel>(Image<TPixel> decoded, ImageTargetFormat target, Stream output, bool flatten)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using var image = decoded;
        switch (target)
        {
            case ImageTargetFormat.Jpeg:
                if (flatten)
                {
                    // in place: the EXIF orientation stays in the metadata
                    image.Mutate(context => context.BackgroundColor(Color.White));
                }
                image.Save(output, new JpegEncoder { Quality = _options.ConvertJpegQuality });
                return new ImageDetails(image.Width, image.Height, "image/jpeg");
            case ImageTargetFormat.Png:
                // the fastest zlib level: a page is decoded and sent at once, and higher levels cost several times the time for a few
                // per cent (a 2000x3000 page: 0.2 s instead of 1.4 s)
                image.Save(output, new PngEncoder
                {
                    CompressionLevel = PngCompressionLevel.BestSpeed,
                    // an opaque source (RGB) gets no alpha channel; otherwise the encoder decides from the image
                    ColorType = typeof(TPixel) == typeof(Rgb24) ? PngColorType.Rgb : null,
                });
                return new ImageDetails(image.Width, image.Height, "image/png");
            default:
                image.Save(output, new WebpEncoder { Quality = _options.ConvertWebpQuality, FileFormat = WebpFileFormatType.Lossy });
                return new ImageDetails(image.Width, image.Height, "image/webp");
        }
    }

    /// <summary>
    /// Decodes an image as 8-bit greyscale (luminance), oriented by its EXIF orientation, reduced by halves (1/2, 1/4, 1/8) as long as
    /// its longest edge stays at least <paramref name="minLongEdge"/>: a JPEG with the scaled IDCT while decoding (no resampling, so
    /// thin lines such as barcode bars stay sharp), other formats with a box filter after decoding. Runs <paramref name="work"/> on the
    /// pixels inside the image slot (for barcode reading); the pixels are in a buffer that is reused for the next page (one per service,
    /// dropped when the service releases its pool), so <paramref name="work"/> must not keep it. Background work runs on the background scheduler.
    /// </summary>
    /// <exception cref="ImageTooLargeException">The image exceeds the pixel or byte limit.</exception>
    /// <exception cref="InvalidDataException">The source is not an image ImageSharp can decode.</exception>
    public Task<T> ReadLuminanceAsync<T>(Stream source, int minLongEdge, Func<LuminanceImage, T> work, CancellationToken cancellationToken = default,
        WorkPriority priority = WorkPriority.Background)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentOutOfRangeException.ThrowIfLessThan(minLongEdge, 16);
        return RunAsync(source, priority, cancellationToken, (input, info) => Run(priority, () =>
        {
            var divisor = HalvingDivisor(Math.Max(info.Width, info.Height), minLongEdge);
            Image<L8> image;
            try
            {
                image = info.MediaType == JpegMediaType && divisor > 1
                    ? JpegDecoder.Instance.Decode<L8>(new JpegDecoderOptions
                    {
                        GeneralOptions = new DecoderOptions
                        {
                            Configuration = _configuration,
                            MaxFrames = 1,
                            TargetSize = new Size(Math.Max(1, info.Width / divisor), Math.Max(1, info.Height / divisor)),
                        },
                        ResizeMode = JpegDecoderResizeMode.IdctOnly,
                    }, input)
                    : Image.Load<L8>(new DecoderOptions { Configuration = _configuration, MaxFrames = 1 }, input);
            }
            catch (Exception exception) when (IsImageFormatException(exception))
            {
                throw new InvalidDataException("The image could not be decoded: " + exception.Message, exception);
            }
            using (image)
            {
                image.Mutate(context =>
                {
                    context.AutoOrient();
                    var size = context.GetCurrentSize();
                    var left = HalvingDivisor(Math.Max(size.Width, size.Height), minLongEdge);
                    if (left > 1)
                    {
                        context.Resize(new ResizeOptions { Mode = ResizeMode.Stretch, Size = new Size(size.Width / left, size.Height / left), Sampler = KnownResamplers.Box });
                    }
                });
                var length = image.Width * image.Height;
                var pixels = RentGrey(length);
                try
                {
                    image.CopyPixelDataTo(MemoryMarshal.Cast<byte, L8>(pixels.AsSpan(0, length)));
                    return work(new LuminanceImage(pixels, image.Width, image.Height));
                }
                finally
                {
                    ReturnGrey(pixels);
                }
            }
        }, cancellationToken));
    }

    /// <summary>
    /// The buffer for <see cref="RentGrey"/>: one for the whole service, not the shared array pool, which keeps such an array per
    /// thread that used it (with the background threads taking turns, four 8 MiB arrays for one book at a time) until a later full
    /// collection finds it unused for a minute. Dropped with the image pool (<see cref="ReleaseRetainedResources"/>).
    /// </summary>
    private byte[]? _grey;

    /// <summary>The kept greyscale buffer if it is large enough, else a new one (rounded up to whole MiB, so pages of about the same size share one)</summary>
    private byte[] RentGrey(int length)
    {
        var buffer = Interlocked.Exchange(ref _grey, null);
        return buffer is not null && buffer.Length >= length ? buffer : GC.AllocateUninitializedArray<byte>((length + GreyRounding - 1) / GreyRounding * GreyRounding);
    }

    /// <summary>Keeps <paramref name="buffer"/> for the next page unless a larger one is kept already (two pages at once are rare)</summary>
    private void ReturnGrey(byte[] buffer)
    {
        if (Volatile.Read(ref _grey) is not { } kept || kept.Length < buffer.Length)
        {
            Volatile.Write(ref _grey, buffer);
        }
    }

    private const int GreyRounding = 1 << 20;

    /// <summary>The largest of 1, 2, 4, 8 that keeps <paramref name="longEdge"/> / divisor at least <paramref name="minLongEdge"/></summary>
    internal static int HalvingDivisor(int longEdge, int minLongEdge)
    {
        var divisor = 1;
        while (divisor < 8 && longEdge / (divisor * 2) >= minLongEdge)
        {
            divisor *= 2;
        }
        return divisor;
    }

    /// <summary>
    /// Verifies that <paramref name="source"/> is a complete, decodable image within the pixel and byte limits by decoding its
    /// first frame (for uploads that are stored as they are). Nothing is written.
    /// </summary>
    /// <returns>The dimensions and the media type of the image.</returns>
    /// <exception cref="ImageTooLargeException">The image exceeds the pixel or byte limit.</exception>
    /// <exception cref="InvalidDataException">The content is not an image ImageSharp can decode, or it is truncated or corrupt.</exception>
    public async Task<ImageDetails> VerifyAsync(Stream source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        return await RunAsync(source, Stream.Null, WorkPriority.Interactive, cancellationToken, (input, info, _) =>
        {
            var decoderOptions = new DecoderOptions { Configuration = _configuration, MaxFrames = 1 };
            using var image = Image.Load<Rgba32>(decoderOptions, input);
            return new ImageDetails(image.Width, image.Height, info.MediaType);
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Composes up to four images into a 2×2 mosaic of <paramref name="width"/> × <paramref name="height"/> (Komga's read list and
    /// collection posters): each image is scaled to fit a quarter (keeping its aspect ratio) and drawn at the top-left of its quarter
    /// on a black background. Images that cannot be decoded or exceed the limits leave their quarter empty. Written as JPEG.
    /// </summary>
    public async Task<ImageDetails> CreateMosaicAsync(IReadOnlyList<byte[]> sources, Stream destination, int width, int height, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 2);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var slot = await _workers.EnterAsync(WorkPriority.Interactive, cancellationToken).ConfigureAwait(false);
        Interlocked.Increment(ref _active);
        try
        {
            await using var output = new PooledBufferStream();
            await Task.Run(() =>
            {
                using var mosaic = new Image<Rgba32>(_configuration, width, height, Color.Black.ToPixel<Rgba32>());
                var cellWidth = width / 2;
                var cellHeight = height / 2;
                for (var index = 0; index < Math.Min(4, sources.Count); index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var data = sources[index];
                    if (data.Length == 0 || data.Length > _options.MaxSourceBytes)
                    {
                        continue;
                    }
                    try
                    {
                        using var input = new MemoryStream(data, false);
                        var info = IdentifyCore(input, _configuration);
                        if (info is null || (long)info.Value.Width * info.Value.Height > _options.MaxImagePixels)
                        {
                            continue;
                        }
                        input.Position = 0;
                        var maxSide = Math.Max(cellWidth, cellHeight);
                        var decoderOptions = new DecoderOptions
                        {
                            Configuration = _configuration,
                            MaxFrames = 1,
                            TargetSize = info.Value.Width > maxSide || info.Value.Height > maxSide ? new Size(maxSide, maxSide) : null,
                        };
                        using var tile = Image.Load<Rgba32>(decoderOptions, input);
                        tile.Mutate(context => context.AutoOrient().Resize(new ResizeOptions
                        {
                            Mode = ResizeMode.Max,
                            Size = new Size(cellWidth, cellHeight),
                            Sampler = KnownResamplers.Lanczos3,
                        }));
                        var x = index % 2 * cellWidth;
                        var y = index / 2 * cellHeight;
                        mosaic.Mutate(context => context.DrawImage(tile, new Point(x, y), 1f));
                    }
                    catch (Exception exception) when (IsImageFormatException(exception))
                    {
                        // leave the quarter empty
                    }
                }
                mosaic.Save(output, new JpegEncoder { Quality = _options.ThumbnailJpegQuality });
            }, cancellationToken).ConfigureAwait(false);
            output.Position = 0;
            await output.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
            return new ImageDetails(width, height, "image/jpeg");
        }
        finally
        {
            slot.Dispose();
            if (Interlocked.Decrement(ref _active) == 0 && !_disposed)
            {
                try
                {
                    _releaseTimer.Change(_options.ReleaseRetainedResourcesAfter, Timeout.InfiniteTimeSpan);
                }
                catch (ObjectDisposedException)
                {
                    // Disposed concurrently: nothing to schedule
                }
            }
        }
    }

    /// <summary>
    /// Encodes a rendered PDF page (<see cref="PdfPageImage.Pixels"/>, read in place) as a JPEG of <paramref name="quality"/> into
    /// <paramref name="destination"/> (written synchronously from a worker thread: pass a file, zip entry or memory stream, not a
    /// response body). A page whose pixels are all gray (text, black and white art) is written as a one-channel grayscale JPEG: the same
    /// pixels, about a fifth less encoding time and no colour planes. Takes a worker slot like every other image operation. The page
    /// stays owned by the caller.
    /// </summary>
    public async Task<ImageDetails> EncodeAsJpegAsync(PdfPageImage page, int quality, Stream destination, CancellationToken cancellationToken = default,
        WorkPriority priority = WorkPriority.Interactive)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(destination);
        if (page.IsJpeg || page.Width < 1 || page.Height < 1)
        {
            throw new ArgumentException("The page has no rendered pixels", nameof(page));
        }
        ObjectDisposedException.ThrowIf(_disposed, this);
        var slot = await _workers.EnterAsync(priority, cancellationToken).ConfigureAwait(false);
        Interlocked.Increment(ref _active);
        try
        {
            await Run(priority, () =>
            {
                var gray = IsGray(page.Pixels.Span, page.BytesPerPixel);
                var encoder = new JpegEncoder { Quality = Math.Clamp(quality, 1, 100), ColorType = gray ? JpegColorType.Luminance : null };
                if (page.Format == PdfPixelFormat.Bgr24)
                {
                    using var image = Image.WrapMemory<Bgr24>(_configuration, page.Pixels, page.Width, page.Height);
                    image.Save(destination, encoder);
                }
                else
                {
                    using var image = Image.WrapMemory<Bgra32>(_configuration, page.Pixels, page.Width, page.Height);
                    image.Save(destination, encoder);
                }
            }, cancellationToken).ConfigureAwait(false);
            return new ImageDetails(page.Width, page.Height, "image/jpeg");
        }
        finally
        {
            slot.Dispose();
            if (Interlocked.Decrement(ref _active) == 0 && !_disposed)
            {
                try
                {
                    _releaseTimer.Change(_options.ReleaseRetainedResourcesAfter, Timeout.InfiniteTimeSpan);
                }
                catch (ObjectDisposedException)
                {
                    // Disposed concurrently: nothing to schedule
                }
            }
        }
    }

    /// <summary>
    /// True when every pixel's blue, green and red differ by at most 2 (rendered text, gray scans); stops at the first coloured pixel.
    /// </summary>
    internal static bool IsGray(ReadOnlySpan<byte> pixels, int bytesPerPixel)
    {
        const int tolerance = 2;
        for (var i = 0; i + 2 < pixels.Length; i += bytesPerPixel)
        {
            int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
            if (Math.Abs(b - g) > tolerance || Math.Abs(g - r) > tolerance || Math.Abs(b - r) > tolerance)
            {
                return false;
            }
        }
        return true;
    }

    /// <inheritdoc />
    public PdfPageImage? DrawPrintPicture(ReadOnlySpan<byte> jpeg, ReadOnlySpan<byte> profile, bool inverted, int minWidth, int minHeight) =>
        _printPictures.Draw(jpeg, profile, inverted, minWidth, minHeight);

    /// <inheritdoc />
    public bool WriteSmallerJpeg(Stream source, Stream destination, int quality)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var start = source.Position;
        var length = source.Length - start;
        using var smaller = new PooledBufferStream();
        if (length <= MaxSourceBytes && TryEncodeSmaller(source, smaller, quality) && smaller.Length <= length * SmallerJpegShare)
        {
            smaller.Position = 0;
            smaller.CopyTo(destination);
            return true;
        }
        source.Position = start;
        source.CopyTo(destination);
        return false;
    }

    /// <summary>A JPEG written again must have at most this share of its bytes, or it stays as it is: another generation of loss for nothing</summary>
    private const double SmallerJpegShare = 0.8;

    private bool TryEncodeSmaller(Stream source, Stream destination, int quality)
    {
        var start = source.Position;
        try
        {
            var info = Image.Identify(new DecoderOptions { Configuration = _configuration, MaxFrames = 1 }, source);
            source.Position = start;
            if (info.Metadata.DecodedImageFormat is not JpegFormat || (long)info.Width * info.Height > _options.MaxImagePixels
                || info.Metadata.GetJpegMetadata().ColorType is JpegColorType.Cmyk or JpegColorType.Ycck)
            {
                return false;
            }
            var gray = info.Metadata.GetJpegMetadata().ColorType == JpegColorType.Luminance;
            using var image = Image.Load<Rgb24>(new DecoderOptions { Configuration = _configuration, MaxFrames = 1 }, source);
            image.Save(destination, new JpegEncoder
            {
                Quality = Math.Clamp(quality, 1, 100),
                ColorType = gray ? JpegColorType.Luminance : JpegColorType.YCbCrRatio420,
            });
            return true;
        }
        catch (Exception exception) when (IsImageFormatException(exception))
        {
            return false;
        }
    }

    /// <summary>
    /// True when <paramref name="data"/> is a JPEG that every viewer decodes the same way outside its container: a YCbCr, RGB or
    /// grayscale JPEG within the pixel limit. CMYK/YCCK JPEGs can depend on the PDF's <c>/Decode</c> array (inverted Adobe CMYK),
    /// so they are rendered instead of being passed through.
    /// </summary>
    public bool IsPlainJpeg(ReadOnlySpan<byte> data)
    {
        try
        {
            var info = Image.Identify(new DecoderOptions { Configuration = ImageSharpConfigurations.Detection, MaxFrames = 1 }, data);
            if (info.Metadata.DecodedImageFormat is not JpegFormat || (long)info.Width * info.Height > _options.MaxImagePixels)
            {
                return false;
            }
            var colour = info.Metadata.GetJpegMetadata().ColorType;
            return colour is not (JpegColorType.Cmyk or JpegColorType.Ycck);
        }
        catch (Exception exception) when (IsImageFormatException(exception))
        {
            return false;
        }
    }

    /// <summary>
    /// Reads the dimensions and format from the image header without decoding the pixels. Does not take a worker slot.
    /// A non-seekable source may be read to its end.
    /// </summary>
    /// <returns>The details, or null when the content is not an image ImageSharp recognizes.</returns>
    public ImageDetails? Identify(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return IdentifyCore(source, _configuration);
    }

    /// <summary>Like <see cref="Identify(Stream)"/>, from bytes already in memory (a prefix can be enough for most formats).</summary>
    public static ImageDetails? Identify(ReadOnlySpan<byte> data)
    {
        try
        {
            var info = Image.Identify(ImageSharpConfigurations.DetectionOptions, data);
            return ToDetails(info);
        }
        catch (Exception exception) when (IsIdentifyFailure(exception))
        {
            return null;
        }
    }

    /// <summary>Returns ImageSharp's pooled buffers to the operating system now (also done automatically when idle).</summary>
    public void ReleaseRetainedResources()
    {
        _configuration.MemoryAllocator.ReleaseRetainedResources();
        Volatile.Write(ref _grey, null);
        _printPictures.Clear();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _releaseTimer.Dispose();
        ReleaseRetainedResources();
    }

    private Task<ImageDetails> RunAsync(Stream source, Stream destination, WorkPriority priority, CancellationToken cancellationToken,
        Func<Stream, ImageDetails, Stream, ImageDetails> work) =>
        RunAsync(source, priority, cancellationToken, async (input, info) =>
        {
            await using var output = new PooledBufferStream();
            var result = await Run(priority, () => Decode(() => work(input, info, output)), cancellationToken).ConfigureAwait(false);
            output.Position = 0;
            await output.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
            return result;
        });

    /// <summary>
    /// Takes a slot of the gate, makes the source seekable, identifies it and checks the limits, then runs <paramref name="work"/> with
    /// the source positioned at its start (the work runs the decoding itself, through <see cref="Run{T}"/>)
    /// </summary>
    private async Task<T> RunAsync<T>(Stream source, WorkPriority priority, CancellationToken cancellationToken, Func<Stream, ImageDetails, Task<T>> work)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var slot = await _workers.EnterAsync(priority, cancellationToken).ConfigureAwait(false);
        Interlocked.Increment(ref _active);
        try
        {
            var input = await GetSeekableSourceAsync(source, cancellationToken).ConfigureAwait(false);
            var ownsInput = !ReferenceEquals(input, source);
            try
            {
                var start = input.Position;
                var info = IdentifyCore(input, _configuration) ?? throw new InvalidDataException("The content is not a supported image.");
                if ((long)info.Width * info.Height > _options.MaxImagePixels)
                {
                    throw new ImageTooLargeException($"The image has {info.Width}x{info.Height} pixels, more than the limit of {_options.MaxImagePixels}.");
                }

                input.Position = start;
                return await work(input, info).ConfigureAwait(false);
            }
            finally
            {
                if (ownsInput)
                {
                    await input.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
        finally
        {
            slot.Dispose();
            if (Interlocked.Decrement(ref _active) == 0 && !_disposed)
            {
                try
                {
                    _releaseTimer.Change(_options.ReleaseRetainedResourcesAfter, Timeout.InfiniteTimeSpan);
                }
                catch (ObjectDisposedException)
                {
                    // Disposed concurrently: nothing to schedule
                }
            }
        }
    }

    /// <summary>
    /// The box to decode into for a thumbnail of <paramref name="crop"/>: each side of the thumbnail box grown by the part's share of
    /// the image on that side (at most 8 times, the largest step of a JPEG's scaled decoding), so the part alone still fills the box
    /// </summary>
    internal static (int Width, int Height) CropBox(int maxWidth, int maxHeight, CoverCrop crop) =>
        ((int)Math.Ceiling(maxWidth * Math.Min(8, 1 / crop.Width)), (int)Math.Ceiling(maxHeight * Math.Min(8, 1 / crop.Height)));

    /// <summary>
    /// The decode size for a JPEG thumbnail: the page scaled (keeping its aspect ratio) so that it covers the fitted thumbnail both
    /// as stored and turned by 90° (EXIF orientation is applied after decoding), plus one pixel against rounding. ImageSharp picks
    /// the smallest IDCT scale whose result is at least this large.
    /// </summary>
    internal static Size JpegTarget(ImageDetails info, int maxWidth, int maxHeight)
    {
        double width = info.Width, height = info.Height;
        var upright = Math.Min(maxWidth / width, maxHeight / height);
        var turned = Math.Min(maxWidth / height, maxHeight / width);
        var scale = Math.Min(1, Math.Max(upright, turned));
        return new Size((int)Math.Ceiling(width * scale) + 1, (int)Math.Ceiling(height * scale) + 1);
    }

    /// <summary>Runs decoding or encoding on the thread pool, or for background work on the background scheduler when there is one</summary>
    private Task<T> Run<T>(WorkPriority priority, Func<T> work, CancellationToken cancellationToken) =>
        priority == WorkPriority.Background && _options.BackgroundScheduler is { } scheduler
            ? Task.Factory.StartNew(work, cancellationToken, TaskCreationOptions.DenyChildAttach | TaskCreationOptions.HideScheduler, scheduler)
            : Task.Run(work, cancellationToken);

    private Task Run(WorkPriority priority, Action work, CancellationToken cancellationToken) =>
        priority == WorkPriority.Background && _options.BackgroundScheduler is { } scheduler
            ? Task.Factory.StartNew(work, cancellationToken, TaskCreationOptions.DenyChildAttach | TaskCreationOptions.HideScheduler, scheduler)
            : Task.Run(work, cancellationToken);

    /// <summary>Maps ImageSharp's decode failures to <see cref="InvalidDataException"/>.</summary>
    private static ImageDetails Decode(Func<ImageDetails> work)
    {
        try
        {
            return work();
        }
        catch (Exception exception) when (IsImageFormatException(exception))
        {
            throw new InvalidDataException("The image could not be decoded: " + exception.Message, exception);
        }
    }

    private async Task<Stream> GetSeekableSourceAsync(Stream source, CancellationToken cancellationToken)
    {
        if (source.CanSeek)
        {
            if (source.Length - source.Position > _options.MaxSourceBytes)
            {
                throw new ImageTooLargeException($"The image is larger than the limit of {_options.MaxSourceBytes} bytes.");
            }

            return source;
        }

        // pooled 64 KiB blocks: an entry of a few hundred KB would otherwise grow a MemoryStream through several large arrays
        return await PooledBufferStream.CopyFromAsync(source, _options.MaxSourceBytes,
            () => new ImageTooLargeException($"The image is larger than the limit of {_options.MaxSourceBytes} bytes."), cancellationToken).ConfigureAwait(false);
    }

    private static ImageDetails? IdentifyCore(Stream source, Configuration configuration)
    {
        try
        {
            var info = Image.Identify(new DecoderOptions { Configuration = configuration, SkipMetadata = true, MaxFrames = 1 }, source);
            return ToDetails(info);
        }
        catch (Exception exception) when (IsIdentifyFailure(exception))
        {
            return null;
        }
    }

    private static ImageDetails? ToDetails(ImageInfo info)
    {
        var mediaType = info.Metadata.DecodedImageFormat?.DefaultMimeType;
        return mediaType is null ? null : new ImageDetails(info.Width, info.Height, mediaType);
    }

    private static bool IsImageFormatException(Exception exception) =>
        exception is UnknownImageFormatException or InvalidImageContentException or NotSupportedException or ImageFormatException;

    /// <summary>
    /// Identification reads nothing but the header of untrusted bytes, so any decoder failure means "not an image we can read": also
    /// the <see cref="NullReferenceException"/> and index errors ImageSharp's JPEG header parser throws on some malformed or truncated
    /// headers (seen with ImageSharp 4.1). Our own code does not run inside these calls, so nothing of ours is hidden.
    /// </summary>
    private static bool IsIdentifyFailure(Exception exception) =>
        IsImageFormatException(exception) || exception is NullReferenceException or IndexOutOfRangeException or ArgumentOutOfRangeException or EndOfStreamException;

    private void ReleaseIfIdle()
    {
        if (Volatile.Read(ref _active) == 0 && !_disposed)
        {
            ReleaseRetainedResources();
        }
    }
}
