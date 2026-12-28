namespace StripWolf.Server.Application.Imaging;

/// <summary>Port: see the adapter <c>ImageService</c></summary>
public interface IImageProcessor
{
    /// <summary>Encoded images larger than this are refused (also the limit for reading a page into memory)</summary>
    long MaxSourceBytes { get; }


    /// <summary>
    /// Creates a cover thumbnail exactly like the StripWolf client: EXIF auto-orient, scaled with Lanczos3 to fit into
    /// <paramref name="maxWidth"/> × <paramref name="maxHeight"/> (keeping the aspect ratio, never upscaling), flattened on
    /// white and written as JPEG (quality <c>ImageServiceOptions.ThumbnailJpegQuality</c>). With <paramref name="crop"/> only that
    /// part of the (oriented) image is used: it is decoded large enough that the part still fills the box. With
    /// <paramref name="alignCropToFold"/> the crop (an automatic wrap-around front cover) is first moved to the fold between spine and
    /// front cover found in the pixels (<see cref="StripWolf.Formats.Images.CoverCrop.AlignToFold"/>); the result tells the part used.
    /// </summary>
    /// <returns>The size of the written thumbnail and its media type (<c>image/jpeg</c>).</returns>
    /// <exception cref="ImageTooLargeException">The image exceeds the pixel or byte limit.</exception>
    /// <exception cref="InvalidDataException">The source is not an image ImageSharp can decode.</exception>
    Task<ImageDetails> CreateThumbnailAsync(Stream source, Stream destination, int maxWidth, int maxHeight, CancellationToken cancellationToken = default,
        WorkPriority priority = WorkPriority.Interactive, StripWolf.Formats.Images.CoverCrop? crop = null, bool alignCropToFold = false);

    /// <summary>
    /// Converts an image to JPEG, PNG or WebP (for pages a browser cannot show, e.g. TIFF). The orientation is kept as stored
    /// (the EXIF orientation travels with the metadata); for JPEG transparency is flattened onto white.
    /// </summary>
    /// <returns>The size of the written image and its media type.</returns>
    /// <exception cref="ImageTooLargeException">The image exceeds the pixel or byte limit.</exception>
    /// <exception cref="InvalidDataException">The source is not an image ImageSharp can decode.</exception>
    Task<ImageDetails> ConvertAsync(Stream source, Stream destination, ImageTargetFormat target, CancellationToken cancellationToken = default, WorkPriority priority = WorkPriority.Interactive);

    /// <summary>
    /// Decodes an image as 8-bit greyscale (luminance), oriented by its EXIF orientation, reduced by halves (1/2, 1/4, 1/8) as long as
    /// its longest edge stays at least <paramref name="minLongEdge"/>: a JPEG with the scaled IDCT while decoding (no resampling, so
    /// thin lines such as barcode bars stay sharp), other formats with a box filter after decoding. Runs <paramref name="work"/> on the
    /// pixels inside the image slot (for barcode reading); the pixels are in a buffer that is reused for the next page (one per service,
    /// dropped when the service releases its pool), so <paramref name="work"/> must not keep it. Background work runs on the background scheduler.
    /// </summary>
    /// <exception cref="ImageTooLargeException">The image exceeds the pixel or byte limit.</exception>
    /// <exception cref="InvalidDataException">The source is not an image ImageSharp can decode.</exception>
    Task<T> ReadLuminanceAsync<T>(Stream source, int minLongEdge, Func<LuminanceImage, T> work, CancellationToken cancellationToken = default, WorkPriority priority = WorkPriority.Background);

    /// <summary>
    /// Verifies that <paramref name="source"/> is a complete, decodable image within the pixel and byte limits by decoding its
    /// first frame (for uploads that are stored as they are). Nothing is written.
    /// </summary>
    /// <returns>The dimensions and the media type of the image.</returns>
    /// <exception cref="ImageTooLargeException">The image exceeds the pixel or byte limit.</exception>
    /// <exception cref="InvalidDataException">The content is not an image ImageSharp can decode, or it is truncated or corrupt.</exception>
    Task<ImageDetails> VerifyAsync(Stream source, CancellationToken cancellationToken = default);

    /// <summary>
    /// Composes up to four images into a 2×2 mosaic of <paramref name="width"/> × <paramref name="height"/> (Komga's read list and
    /// collection posters): each image is scaled to fit a quarter (keeping its aspect ratio) and drawn at the top-left of its quarter
    /// on a black background. Images that cannot be decoded or exceed the limits leave their quarter empty. Written as JPEG.
    /// </summary>
    Task<ImageDetails> CreateMosaicAsync(IReadOnlyList<byte[]> sources, Stream destination, int width, int height, CancellationToken cancellationToken = default);

    /// <summary>
    /// Encodes a rendered PDF page (<see cref="PdfPageImage.Pixels"/>, read in place) as a JPEG of <paramref name="quality"/> into
    /// <paramref name="destination"/> (written synchronously from a worker thread: pass a file, zip entry or memory stream, not a
    /// response body). A page whose pixels are all gray (text, black and white art) is written as a one-channel grayscale JPEG: the same
    /// pixels, about a fifth less encoding time and no colour planes. Takes a worker slot like every other image operation. The page
    /// stays owned by the caller.
    /// </summary>
    Task<ImageDetails> EncodeAsJpegAsync(PdfPageImage page, int quality, Stream destination, CancellationToken cancellationToken = default, WorkPriority priority = WorkPriority.Interactive);

    /// <summary>
    /// Writes a page image with fewer bytes (docs/architecture.md, "Smaller copies"), in the format that suits it: a page without
    /// colour and without soft shading (line art, screentones) as a PNG of 16 greys, every other one as a JPEG of quality 90 with halved
    /// colour planes. With <paramref name="reduce"/> a page far larger than a screen shows is scaled down first
    /// (<see cref="SmallerPageSize"/>). The image is written unchanged when the new one would hardly be smaller, or when it cannot be written
    /// again faithfully: transparency, an animation, too many pixels, damaged data. Runs on the calling
    /// thread without a worker slot. A page stored in printing inks (CMYK) gets screen colours: those of its colour profile, or without one
    /// the ones browsers show. <paramref name="source"/> must be seekable and is read from its position.
    /// </summary>
    /// <returns>The new image, null when the image was copied unchanged.</returns>
    SmallerImage? WriteSmaller(Stream source, Stream destination, bool reduce);

    /// <summary>
    /// The picture of a print PDF, a sequential JPEG of the four printing inks (CMYK or YCCK) with their colour profile, in
    /// sRGB: reduced by halves (1/2, 1/4, 1/8) while decoding, as long as it stays at least <paramref name="minWidth"/> ×
    /// <paramref name="minHeight"/>. A sample of 0 means no ink, or 255 does when <paramref name="inverted"/>. Null for anything else (another kind of JPEG or profile, damaged data, too many pixels). Runs on the
    /// calling thread without a worker slot. The caller disposes the picture.
    /// </summary>
    PdfPageImage? DrawPrintPicture(ReadOnlySpan<byte> jpeg, ReadOnlySpan<byte> profile, bool inverted, int minWidth, int minHeight);

    /// <summary>
    /// True when <paramref name="data"/> is a JPEG that every viewer decodes the same way outside its container: a YCbCr, RGB or
    /// grayscale JPEG within the pixel limit. CMYK/YCCK JPEGs can depend on the PDF's <c>/Decode</c> array (inverted Adobe CMYK),
    /// so they are rendered instead of being passed through.
    /// </summary>
    bool IsPlainJpeg(ReadOnlySpan<byte> data);

    /// <summary>
    /// Reads the dimensions and format from the image header without decoding the pixels. Does not take a worker slot.
    /// A non-seekable source may be read to its end.
    /// </summary>
    /// <returns>The details, or null when the content is not an image ImageSharp recognizes.</returns>
    ImageDetails? Identify(Stream source);

    /// <summary>Returns ImageSharp's pooled buffers to the operating system now (also done automatically when idle).</summary>
    void ReleaseRetainedResources();

}
