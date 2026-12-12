using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Memory;
using StripWolf.Server.Application.Imaging;

namespace StripWolf.Server.Files.Images;

/// <summary>
/// Format detection and identification of page images (headers only, nothing is decoded) with ImageSharp's detectors, for the
/// formats <see cref="ImageHeaders"/> does not read itself. Decoding and encoding is the imaging adapter's work
/// (<see cref="IImageProcessor"/>).
/// </summary>
internal static class ImageDetection
{
    /// <summary>A small pool: nothing is decoded with it</summary>
    private const int PoolMegabytes = 4;

    private static readonly Lazy<Configuration> LazyConfiguration = new(() =>
    {
        var configuration = Configuration.Default.Clone();
        configuration.MemoryAllocator = MemoryAllocator.Create(new MemoryAllocatorOptions { MaximumPoolSizeMegabytes = PoolMegabytes });
        return configuration;
    });

    /// <summary>Decoder options for detection and identification: skip metadata, first frame only</summary>
    private static DecoderOptions Options => new() { Configuration = LazyConfiguration.Value, SkipMetadata = true, MaxFrames = 1 };

    /// <summary>The media type of the image the header starts, null when it is none ImageSharp knows</summary>
    public static string? DetectMediaType(ReadOnlySpan<byte> header)
    {
        try
        {
            return Image.DetectFormat(Options, header).DefaultMimeType;
        }
        catch (UnknownImageFormatException)
        {
            return null;
        }
    }

    /// <summary>Size and media type of the image, null when it cannot be identified</summary>
    public static ImageDetails? Identify(Stream source)
    {
        try
        {
            var info = Image.Identify(Options, source);
            var mediaType = info.Metadata.DecodedImageFormat?.DefaultMimeType;
            return mediaType is null ? null : new ImageDetails(info.Width, info.Height, mediaType);
        }
        catch (Exception exception) when (IsIdentifyFailure(exception))
        {
            return null;
        }
    }

    /// <summary>
    /// Identification reads nothing but the header of untrusted bytes, so any decoder failure means "not an image we can read": also
    /// the <see cref="NullReferenceException"/> and index errors ImageSharp's JPEG header parser throws on some malformed or truncated
    /// headers (seen with ImageSharp 4.1). Our own code does not run inside these calls, so nothing of ours is hidden.
    /// </summary>
    private static bool IsIdentifyFailure(Exception exception) =>
        exception is UnknownImageFormatException or InvalidImageContentException or NotSupportedException or ImageFormatException
            or NullReferenceException or IndexOutOfRangeException or ArgumentOutOfRangeException or EndOfStreamException;
}
