namespace StripWolf.Server.Core.Images;

/// <summary>Dimensions and media type of an image.</summary>
/// <param name="Width">Width in pixels (as stored, before EXIF orientation).</param>
/// <param name="Height">Height in pixels (as stored, before EXIF orientation).</param>
/// <param name="MediaType">The media type, e.g. <c>image/jpeg</c>.</param>
public readonly record struct ImageDetails(int Width, int Height, string MediaType);

/// <summary>The output format of <see cref="ImageService.ConvertAsync"/>.</summary>
public enum ImageTargetFormat
{
    /// <summary>JPEG (transparency is flattened onto white).</summary>
    Jpeg,

    /// <summary>PNG.</summary>
    Png,

    /// <summary>WebP (lossy).</summary>
    Webp,
}

/// <summary>Settings of <see cref="ImageService"/>.</summary>
public sealed class ImageServiceOptions
{
    /// <summary>Images with more pixels (width × height) are refused before decoding: decompression-bomb guard.</summary>
    public long MaxImagePixels { get; init; } = 100_000_000;

    /// <summary>
    /// How many decode/encode operations background work (covers of a scan, conversions) may run at the same time; interactive
    /// requests may use one slot more and are served before waiting background work (<see cref="Threading.PriorityGate"/>).
    /// </summary>
    public int MaxConcurrency { get; init; } = 2;

    /// <summary>
    /// Where background decoding and encoding runs (low-priority threads of the host); null: the thread pool, like interactive work.
    /// </summary>
    public TaskScheduler? BackgroundScheduler { get; init; }

    /// <summary>Source images larger than this many bytes are refused (they are buffered in memory for decoding).</summary>
    public long MaxSourceBytes { get; init; } = 200L * 1024 * 1024;

    /// <summary>Upper bound of ImageSharp's buffer pool, in megabytes (buffers beyond it are allocated and freed per use).</summary>
    public int MemoryPoolMegabytes { get; init; } = 32;

    /// <summary>After this long without image work the pooled buffers are released, so an idle server gives memory back.</summary>
    public TimeSpan ReleaseRetainedResourcesAfter { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>JPEG quality of thumbnails (StripWolf uses 85).</summary>
    public int ThumbnailJpegQuality { get; init; } = 85;

    /// <summary>JPEG quality of converted pages.</summary>
    public int ConvertJpegQuality { get; init; } = 90;

    /// <summary>WebP quality of converted pages.</summary>
    public int ConvertWebpQuality { get; init; } = 85;
}

/// <summary>Thrown when an image is refused because of its size (pixels or bytes).</summary>
public sealed class ImageTooLargeException(string message) : IOException(message);
