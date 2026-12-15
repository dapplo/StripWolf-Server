using StripWolf.Server.Domain.Search;


namespace StripWolf.Server.Application.Persistence;

/// <summary>
/// What the host needs to stream a book file or its pages. <see cref="ConvertedFile"/>: the CBZ a library conversion stored for the
/// book's current file (<c>book.converted_file</c> while its stamp matches), or null; the file itself may be gone.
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
    string? ConvertedFile = null);


/// <summary>
/// One stored page of a book (1-based number), with ComicInfo's page types (space separated), double page and bookmark;
/// <see cref="Skip"/>: an admin marked the page's image as a repeated page to skip (library option hashPages, docs/architecture.md,
/// "Repeated pages"); never set on every page of a book
/// </summary>
public sealed record BookPageInfo(int Number, string FileName, string MediaType, int? Width, int? Height, long? FileSize,
    string? PageType = null, bool DoublePage = false, string? Bookmark = null, bool Skip = false);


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
