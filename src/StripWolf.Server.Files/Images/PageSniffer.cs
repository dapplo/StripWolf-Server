namespace StripWolf.Server.Files.Images;

/// <summary>The page media type of the first bytes of an entry: the signatures of <see cref="PageMediaTypes"/>, then ImageSharp.</summary>
public static class PageSniffer
{
    /// <summary>
    /// <see cref="PageMediaTypes.Sniff"/>, and for the rest (TGA, PBM, ICO, ... and content that is no image) ImageSharp's
    /// detectors (only reached for exotic formats and for entries that are not images at all).
    /// </summary>
    /// <returns>The media type, or null when the bytes are not a known image format.</returns>
    public static string? Sniff(ReadOnlySpan<byte> header) =>
        PageMediaTypes.Sniff(header) ?? (header.IsEmpty ? null : ImageDetection.DetectMediaType(header));
}
