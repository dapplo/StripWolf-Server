namespace StripWolf.Server.Application.Conversion;

/// <summary>
/// The pages of a CBZ the server made. Those of a smaller copy: numbered like the original's, but a page may have another format, and so another ending, and fewer
/// pixels (docs/architecture.md, "Smaller copies"). The database describes the original's pages until the copy takes its place.
/// </summary>
public static class ConvertedPages
{
    /// <summary>The endings of the formats <see cref="IImageProcessor.WriteSmaller"/> writes, with their media types</summary>
    private static readonly string[] Written = ["image/jpeg", "image/png"];

    /// <summary>The entry name of page <paramref name="number"/> in a CBZ made by a conversion (PDF pages are rendered as JPEG)</summary>
    public static string ConvertedEntryName(BookFileInfo info, int number, string mediaType) =>
        PdfPages.IsPdf(info) ? PdfPages.PdfEntryName(number) : PageEntryName(number, mediaType);

    /// <summary>The entry name of page <paramref name="number"/> in a CBZ made from an EPUB or a solid archive: <c>0001.jpg</c> …</summary>
    public static string PageEntryName(int number, string mediaType) =>
        number.ToString("D4", System.Globalization.CultureInfo.InvariantCulture) + Extension(mediaType);

    /// <summary>The ending of an image file of this media type (<c>.jpg</c> for an unknown one)</summary>
    internal static string Extension(string mediaType) => mediaType switch
    {
        "image/png" => ".png",
        "image/gif" => ".gif",
        "image/webp" => ".webp",
        "image/avif" => ".avif",
        "image/bmp" => ".bmp",
        "image/tiff" => ".tif",
        "image/jxl" => ".jxl",
        "image/heif" or "image/heic" => ".heic",
        _ => ".jpg",
    };

    /// <summary>The entry of a page in a CBZ made by a conversion and its media type there; null when it has none</summary>
    public static (ComicArchiveEntry Entry, string MediaType)? Find(IComicArchive cbz, int number, string mediaType)
    {
        if (cbz.FindEntry(PageEntryName(number, mediaType)) is { } entry)
        {
            return (entry, mediaType);
        }
        foreach (var other in Written)
        {
            if (cbz.FindEntry(PageEntryName(number, other)) is { } written)
            {
                return (written, other);
            }
        }
        return null;
    }

    /// <summary>
    /// <paramref name="pages"/> as they are in <paramref name="cbz"/>, a smaller copy or another CBZ a conversion made: entry name, media type and size
    /// </summary>
    /// <exception cref="IOException">The copy cannot be read or lacks a page.</exception>
    public static List<BookPageInfo> Read(IComicFiles files, string cbz, IReadOnlyList<BookPageInfo> pages, CancellationToken cancellationToken)
    {
        try
        {
            var found = files.Analyze(cbz, cancellationToken: cancellationToken).Pages.ToDictionary(page => page.FileName, StringComparer.Ordinal);
            using var archive = files.Open(cbz, null, BookFormat.Cbz);
            return pages.Select(page => Find(archive, page.Number, page.MediaType) is { } at && found.TryGetValue(at.Entry.Name, out var written)
                ? page with { FileName = at.Entry.Name, MediaType = written.MediaType, Width = written.Width, Height = written.Height, FileSize = at.Entry.Size }
                : throw new IOException($"Page {page.Number} is missing from the CBZ")).ToList();
        }
        catch (Exception exception) when (exception is ArchiveException or InvalidDataException)
        {
            throw new IOException("The CBZ cannot be read: " + exception.Message, exception);
        }
    }
}
