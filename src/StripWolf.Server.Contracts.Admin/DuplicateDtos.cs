namespace StripWolf.Server.Contracts.Admin;

/// <summary>Why books form a duplicate group (<see cref="DuplicateGroupDto.Reason"/>, the <c>reason</c> filter)</summary>
public static class DuplicateReasons
{
    /// <summary>The files are identical: the same XXH128 hash (needs the library option <c>hashFiles</c>, on by default)</summary>
    public const string File = "FILE";

    /// <summary>The books have the same ISBN (from ComicInfo.xml, EPUB metadata, a barcode or an edit) but are different files</summary>
    public const string Isbn = "ISBN";

    /// <summary>
    /// The books have the same barcode number that is not an ISBN (an EAN, UPC or other GTIN, from ComicInfo.xml or a back-cover
    /// barcode) but are different files. Codes shared by every issue of a periodical (ISSN, press codes, US comic UPCs without the
    /// issue add-on) never group.
    /// </summary>
    public const string Gtin = "GTIN";

    public static readonly IReadOnlyList<string> All = [File, Isbn, Gtin];
}

/// <summary>
/// <c>GET /api/stripwolf/v1/duplicates</c>: one group of books that are the same comic, in one library or across libraries the caller
/// can see
/// </summary>
/// <param name="Reason">One of <see cref="DuplicateReasons"/></param>
/// <param name="Key">
/// The file hash (<c>FILE</c>), the ISBN (<c>ISBN</c>) or the barcode number (<c>GTIN</c>: EAN-13 or EAN-8 digits, with an add-on as
/// <c>main+addon</c>) the books share
/// </param>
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
/// <param name="GtinSource">
/// In a <c>GTIN</c> group: where this book's barcode number came from, <c>COMICINFO</c> (the ComicInfo.xml GTIN) or <c>BARCODE</c>
/// (read from the back cover); null in other groups
/// </param>
/// <param name="OtherIsbn">
/// In an <c>ISBN</c> group: the group's ISBN is only one of this book's other ISBNs (read beside its own on the imprint page, such as
/// a digital album's print edition), its own ISBN (<paramref name="Isbn"/>) is another one: perhaps not the same album
/// </param>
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
    bool Converted = false,
    string? GtinSource = null,
    bool OtherIsbn = false);

/// <summary>One series of a <see cref="SameNameSeriesGroupDto"/></summary>
/// <param name="Id">The series</param>
/// <param name="Title">Its title</param>
/// <param name="Folder">Its folder relative to the library folder (or write folder) it lies in</param>
/// <param name="Books">Its books that have a number</param>
public sealed record SameNameSeriesDto(string Id, string Title, string Folder, int Books);

/// <summary>
/// <c>GET admin/duplicates/series</c>: series of one library whose names are the same once folded (case, accents, punctuation,
/// collection status tags), usually a series folder that exists twice
/// </summary>
/// <param name="LibraryId">The library</param>
/// <param name="LibraryName">Its name</param>
/// <param name="Name">The name they share</param>
/// <param name="Series">The series, at least two</param>
/// <param name="SharedNumbers">Book numbers more than one of them has: likely the same books twice</param>
public sealed record SameNameSeriesGroupDto(string LibraryId, string LibraryName, string Name, IReadOnlyList<SameNameSeriesDto> Series, IReadOnlyList<string> SharedNumbers);
