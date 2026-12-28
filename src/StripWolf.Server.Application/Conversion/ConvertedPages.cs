namespace StripWolf.Server.Application.Conversion;

/// <summary>
/// The pages of a CBZ the server made. Those of a smaller copy: numbered like the original's, but a page may have another format, and so another ending, and fewer
/// pixels (docs/architecture.md, "Smaller copies"). The database describes the original's pages until the copy takes its place.
/// </summary>
public static class ConvertedPages
{
    /// <summary>The endings of the formats <see cref="IImageProcessor.WriteSmaller"/> writes, with their media types</summary>
    private static readonly string[] Written = ["image/jpeg", "image/png"];

    /// <summary>The entry of a page in a CBZ made by a conversion and its media type there; null when it has none</summary>
    public static (ComicArchiveEntry Entry, string MediaType)? Find(IComicArchive cbz, int number, string mediaType)
    {
        if (cbz.FindEntry(ConversionService.PageEntryName(number, mediaType)) is { } entry)
        {
            return (entry, mediaType);
        }
        foreach (var other in Written)
        {
            if (cbz.FindEntry(ConversionService.PageEntryName(number, other)) is { } written)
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
