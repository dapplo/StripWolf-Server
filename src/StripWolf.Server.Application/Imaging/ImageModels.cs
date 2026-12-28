namespace StripWolf.Server.Application.Imaging;

/// <summary>Dimensions and media type of an image.</summary>
/// <param name="Width">Width in pixels (as stored, before EXIF orientation).</param>
/// <param name="Height">Height in pixels (as stored, before EXIF orientation).</param>
/// <param name="MediaType">The media type, e.g. <c>image/jpeg</c>.</param>
/// <param name="Crop">For a cover thumbnail made from a part of the page: the part used (moved to the spine's fold when asked)</param>
public readonly record struct ImageDetails(int Width, int Height, string MediaType, StripWolf.Formats.Images.CoverCrop? Crop = null);

/// <summary>The output format of <c>ImageService.ConvertAsync</c>.</summary>
public enum ImageTargetFormat
{
    /// <summary>JPEG (transparency is flattened onto white).</summary>
    Jpeg,

    /// <summary>PNG.</summary>
    Png,

    /// <summary>WebP (lossy).</summary>
    Webp,
}

/// <summary>Thrown when an image is refused because of its size (pixels or bytes).</summary>
public sealed class ImageTooLargeException(string message) : IOException(message);

/// <summary>A page image written with fewer bytes (<see cref="IImageProcessor.WriteSmaller"/>)</summary>
/// <param name="MediaType"><c>image/jpeg</c> or <c>image/png</c></param>
/// <param name="FromInks">The page was stored in printing inks (CMYK) and has screen colours now: what a printer needs is lost</param>
public readonly record struct SmallerImage(string MediaType, bool FromInks);
