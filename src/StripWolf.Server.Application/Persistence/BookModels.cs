namespace StripWolf.Server.Application.Persistence;

/// <summary>
/// What the host needs to stream a book file or its pages. <see cref="ConvertedFile"/>: the CBZ a library conversion stored for the
/// book's current file (<c>book.converted_file</c> while its stamp matches), or null; the file itself may be gone.
/// <see cref="Smaller"/>: that CBZ is a smaller copy an admin asked for, so the pages come from it whatever the book's own format is.
/// </summary>
public sealed record BookFileInfo(
    string Id,
    string SeriesId,
    string LibraryId,
    string Name,
    string Url,
    long FileSize,
    DateTime FileLastModified,
    string FileHash,
    string MediaStatus,
    string MediaType,
    int PageCount,
    bool Deleted,
    string? ContentKind = null,
    bool Solid = false,
    DateTime LastModified = default,
    string? ConvertedFile = null,
    bool Smaller = false);


/// <summary>
/// One stored page of a book (1-based number), with ComicInfo's page types (space separated), double page and bookmark;
/// <see cref="Skip"/>: an admin marked the page's image as a repeated page to skip (library option hashPages, docs/architecture.md,
/// "Repeated pages"); never set on every page of a book. <see cref="FileName"/> is the page's archive entry only when the database has
/// to keep it, else "" and <see cref="Crc32"/> with the size says which entry it is (<see cref="Reading.PageEntryFinder"/>); "" without
/// a checksum for a PDF page.
/// </summary>
public sealed record BookPageInfo(int Number, string FileName, string MediaType, int? Width, int? Height, long? FileSize,
    string? PageType = null, bool DoublePage = false, string? Bookmark = null, bool Skip = false, uint? Crc32 = null)
{
    /// <summary>What finds the back cover among the book's pages (<see cref="StripWolf.Formats.Images.BookCovers.BackCoverCandidates"/>)</summary>
    public StripWolf.Formats.Images.BookPageShape Shape => new(Width, Height, PageType, Skip);

    /// <summary>
    /// The page a book's cover is made from (1-based), of all its pages in order: the first page typed FrontCover, else the first one a
    /// reader shows (<see cref="ComicInfoPages.CoverPage(IReadOnlyList{string?}, IReadOnlySet{int}?)"/>; in SQL <c>CoverPageSql</c>)
    /// </summary>
    public static int CoverPageOf(IReadOnlyList<BookPageInfo> pages) =>
        ComicInfoPages.CoverPage(pages.Select(page => page.PageType).ToList(), pages.Where(page => page.Skip).Select(page => page.Number).ToHashSet());
}


/// <summary>Which superseded books (originals replaced by an upload, see docs/architecture.md) a book search returns</summary>
public enum SupersededFilter
{
    /// <summary>Leave out books with a live replacement the caller can see (the default everywhere)</summary>
    Hide,

    /// <summary>Only such books (admins: <c>GET /api/v1/books?superseded=true</c>)</summary>
    Only,

    /// <summary>Both</summary>
    Include,
}
