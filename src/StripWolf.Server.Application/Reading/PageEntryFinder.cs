namespace StripWolf.Server.Application.Reading;

/// <summary>
/// Which entry of an open archive a stored page is (docs/architecture.md, "Page rows"). The database keeps the entry name of a page only
/// when it has to; the CRC-32 and size the archive's entry list declares say which entry the others are, whatever the page order is
/// based on (names, the spine of an EPUB, an ACBF document).
/// </summary>
public static class PageEntryFinder
{
    /// <summary>
    /// The entry of <paramref name="page"/>, null when it is not there. When the file was changed after its analysis and no entry has the
    /// page's checksum, the entry at the page's place in page order, as long as the file still has <paramref name="pageCount"/> pages:
    /// the next scan analyzes the file again.
    /// </summary>
    public static ComicArchiveEntry? Find(IComicArchive archive, BookPageInfo page, int pageCount)
    {
        if (page.FileName.Length > 0)
        {
            return archive.FindEntry(page.FileName);
        }
        if (page.Crc32 is not { } crc || page.FileSize is not { } size)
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
        return names.Count == pageCount && page.Number >= 1 && page.Number <= names.Count ? archive.FindEntry(names[page.Number - 1]) : null;
    }

    /// <summary>The pages with their entry names filled in (a page that is not found keeps none)</summary>
    public static List<BookPageInfo> Name(IComicArchive archive, IReadOnlyList<BookPageInfo> pages, int pageCount) =>
        pages.Select(page => page.FileName.Length == 0 && Find(archive, page, pageCount) is { } entry ? page with { FileName = entry.Name } : page).ToList();
}
