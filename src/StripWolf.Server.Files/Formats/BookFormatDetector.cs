using StripWolf.Formats.Containers;

namespace StripWolf.Server.Files.Formats;

/// <summary>
/// Recognizes book files by their first bytes (magic numbers), like Komga's content detection; the extension is ignored.
/// (The one case where the extension matters, a ".epub" that is a plain ZIP, is decided by <c>BookAnalyzer</c>, as in Komga.)
/// The detection itself is <see cref="ComicContainerDetector"/> in the shared Formats package, which the StripWolf app uses too;
/// this maps its result to the server's <see cref="BookFormat"/> and Komga's media types.
/// </summary>
public static class BookFormatDetector
{
    /// <summary>How many bytes from the start of a file the detection looks at.</summary>
    public const int HeaderSize = ComicContainerDetector.HeaderSize;

    /// <summary>Detects the format of a file from its first <see cref="HeaderSize"/> bytes.</summary>
    /// <returns>The format, or null when the content is not a supported book format.</returns>
    public static DetectedBookFormat? Detect(string path) => ToBookFormat(ComicContainerDetector.Detect(path));

    /// <summary>Detects the format from the first bytes of a file.</summary>
    /// <param name="header">The first bytes of the file (<see cref="HeaderSize"/> is enough).</param>
    /// <returns>The format, or null when the content is not a supported book format.</returns>
    public static DetectedBookFormat? Detect(ReadOnlySpan<byte> header) => ToBookFormat(ComicContainerDetector.Detect(header));

    private static DetectedBookFormat? ToBookFormat(DetectedContainer? detected)
    {
        if (detected is not { } container)
        {
            return null;
        }

        var format = container.Container switch
        {
            ComicContainer.Zip => BookFormat.Cbz,
            ComicContainer.Rar => BookFormat.Cbr,
            ComicContainer.SevenZip => BookFormat.Cb7,
            ComicContainer.Tar => BookFormat.Cbt,
            ComicContainer.Pdf => BookFormat.Pdf,
            ComicContainer.Epub => BookFormat.Epub,
            ComicContainer.Acbf => BookFormat.Acbf,
            _ => throw new ArgumentOutOfRangeException(nameof(detected), container.Container, null),
        };
        return new DetectedBookFormat(format, BookFormats.GetMediaType(format, container.RarVersion));
    }
}
