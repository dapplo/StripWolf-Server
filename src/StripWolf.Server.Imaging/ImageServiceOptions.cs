

namespace StripWolf.Server.Imaging;

/// <summary>Settings of <see cref="ImageService"/>.</summary>
public sealed class ImageServiceOptions
{
    /// <summary>Images with more pixels (width × height) are refused before decoding: decompression-bomb guard.</summary>
    public long MaxImagePixels { get; init; } = 100_000_000;

    /// <summary>
    /// How many decode/encode operations background work (covers of a scan, conversions) may run at the same time; interactive
    /// requests may use one slot more and are served before waiting background work (<see cref="StripWolf.Server.Application.Threading.PriorityGate"/>).
    /// </summary>
    public int MaxConcurrency { get; init; } = 2;

    /// <summary>
    /// The background operations at the same time when that may change while the service runs (more books searched for barcodes at
    /// the same time need as many decodes); null: always <see cref="MaxConcurrency"/>
    /// </summary>
    public Func<int>? BackgroundConcurrency { get; init; }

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
