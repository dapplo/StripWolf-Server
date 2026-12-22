namespace StripWolf.Server.Application.Reading;

/// <summary>
/// Which entry of an open archive a stored page is (docs/architecture.md, "Page rows"). The database keeps the entry name of a page only
/// when it has to; the CRC-32 and size the archive's entry list declares say which entry the others are, whatever the page order is
/// based on (names, the spine of an EPUB, an ACBF document). The rule itself is the helpers' too (<see cref="PageEntryMatch"/>).
/// </summary>
public static class PageEntryFinder
{
    /// <summary>
    /// The entry of <paramref name="page"/>, null when it is not there. When the file was changed after its analysis and no entry has the
    /// page's checksum, the entry at the page's place in page order, as long as the file still has <paramref name="pageCount"/> pages:
    /// the next scan analyzes the file again.
    /// </summary>
    public static ComicArchiveEntry? Find(IComicArchive archive, BookPageInfo page, int pageCount) =>
        PageEntryMatch.Find(archive, page.FileName, page.Crc32, page.FileSize, page.Number, pageCount);

    /// <summary>The pages with their entry names filled in (a page that is not found keeps none)</summary>
    public static List<BookPageInfo> Name(IComicArchive archive, IReadOnlyList<BookPageInfo> pages, int pageCount) =>
        pages.Select(page => page.FileName.Length == 0 && Find(archive, page, pageCount) is { } entry ? page with { FileName = entry.Name } : page).ToList();
}
