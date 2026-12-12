namespace StripWolf.Server.Contracts.StripWolf;

/// <summary>Why books form a duplicate group (<see cref="DuplicateGroupDto.Reason"/>, the <c>reason</c> filter)</summary>
public static class DuplicateReasons
{
    /// <summary>The files are identical: the same XXH128 hash (needs the library option <c>hashFiles</c>, on by default)</summary>
    public const string File = "FILE";

    /// <summary>The books have the same ISBN (from ComicInfo.xml, EPUB metadata, a barcode or an edit) but are different files</summary>
    public const string Isbn = "ISBN";

    public static readonly IReadOnlyList<string> All = [File, Isbn];
}

/// <summary>
/// <c>GET /api/stripwolf/v1/duplicates</c>: one group of books that are the same comic, in one library or across libraries the caller
/// can see
/// </summary>
/// <param name="Reason">One of <see cref="DuplicateReasons"/></param>
/// <param name="Key">The file hash (<c>FILE</c>) or the ISBN (<c>ISBN</c>) the books share</param>
/// <param name="Books">The books, at least two, ordered by library, series and number</param>
/// <param name="KeptBookId">
/// The copy an admin chose to keep (<c>PUT duplicates/choice</c>), null while undecided or when the chosen book is no longer one of
/// the group's books; the other books of a decided group are the ones <c>GET duplicates/cleanup</c> lists
/// </param>
public sealed record DuplicateGroupDto(string Reason, string Key, IReadOnlyList<DuplicateBookDto> Books, string? KeptBookId = null);

/// <summary><c>PUT /api/stripwolf/v1/duplicates/choice</c>: keep <paramref name="KeptBookId"/> of the group (<paramref name="Reason"/>, <paramref name="Key"/>)</summary>
public sealed record DuplicateChoiceDto(string Reason, string Key, string KeptBookId);

/// <summary>One book of a <see cref="DuplicateGroupDto"/></summary>
/// <param name="Id">The book</param>
/// <param name="SeriesId">Its series</param>
/// <param name="LibraryId">Its library</param>
/// <param name="LibraryName">The library's name</param>
/// <param name="SeriesTitle">The series title</param>
/// <param name="Title">The book title</param>
/// <param name="Number">The book number</param>
/// <param name="Path">The file's path inside the library root</param>
/// <param name="Size">File size in bytes</param>
/// <param name="Format">CBZ, CBR, CB7, CBT, PDF, EPUB (by content)</param>
/// <param name="PagesCount">Pages (0 while not analyzed)</param>
/// <param name="Isbn">The book's ISBN, empty without one</param>
/// <param name="IsbnSource">Where the ISBN came from (<c>BookMetadataDto.isbnSource</c>), null without one</param>
/// <param name="ReadPage">The caller's read progress: the page, null when not started</param>
/// <param name="Completed">The caller has read the book</param>
/// <param name="Writable">The server may delete the file: it lies in its library's write folder, or the library is writable</param>
/// <param name="Converted">The server stored a CBZ made from this book in its library's write folder (<c>convertToCbz</c>); deleting the book deletes that CBZ too</param>
public sealed record DuplicateBookDto(
    string Id,
    string SeriesId,
    string LibraryId,
    string LibraryName,
    string SeriesTitle,
    string Title,
    string Number,
    string Path,
    long Size,
    string Format,
    int PagesCount,
    string Isbn,
    string? IsbnSource,
    int? ReadPage,
    bool Completed,
    bool Writable = false,
    bool Converted = false);
