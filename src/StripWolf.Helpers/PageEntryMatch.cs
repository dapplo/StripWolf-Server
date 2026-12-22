using StripWolf.Formats.Archives;

namespace StripWolf.Helpers;

/// <summary>
/// Which entry of an archive a page of the server is. The server knows the entry's name only when it has to; the CRC-32 and size the
/// archive's entry list declares say which entry the others are, whatever the page order is based on (names, the spine of an EPUB, an
/// ACBF document).
/// </summary>
public static class PageEntryMatch
{
    /// <summary>
    /// The entry of a page, null when it is not there. When the file was changed after its analysis and no entry has the page's
    /// checksum, the entry at the page's place in page order, as long as the file still has <paramref name="pageCount"/> pages.
    /// </summary>
    /// <param name="archive">The open archive</param>
    /// <param name="fileName">The page's entry when the server knows its name, else ""</param>
    /// <param name="crc32">The entry's checksum</param>
    /// <param name="fileSize">The entry's size</param>
    /// <param name="number">The page's 1-based number</param>
    /// <param name="pageCount">The pages of the book</param>
    public static ComicArchiveEntry? Find(IComicArchive archive, string fileName, uint? crc32, long? fileSize, int number, int pageCount)
    {
        if (fileName.Length > 0)
        {
            return archive.FindEntry(fileName);
        }
        if (crc32 is not { } crc || fileSize is not { } size)
        {
            return null;
        }
        ComicArchiveEntry? other = null;
        foreach (var entry in archive.Entries)
        {
            if (entry.Crc32 == crc && entry.Size == size)
            {
                if (PageEntries.IsCandidate(entry.Name))
                {
                    return entry;
                }
                // the same bytes in a file that is no page by its name (an EPUB may name its images anything)
                other ??= entry;
            }
        }
        if (other is not null)
        {
            return other;
        }
        var names = PageEntries.PagesByName(archive.Entries.Select(entry => entry.Name));
        return names.Count == pageCount && number >= 1 && number <= names.Count ? archive.FindEntry(names[number - 1]) : null;
    }
}
