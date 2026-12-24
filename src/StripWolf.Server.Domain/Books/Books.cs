using StripWolf.Server.Domain.Formats;
namespace StripWolf.Server.Domain;

/// <summary>Komga's <c>Book</c> (field order as Komga)</summary>
public sealed record Book
{
    public string Id { get; init; } = "";
    public string SeriesId { get; init; } = "";
    public string SeriesTitle { get; init; } = "";
    public string LibraryId { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>The file path; Komga sends only the file name to non-admins</summary>
    public string Url { get; init; } = "";
    /// <summary>1-based position of the book in its series (natural order of the file names)</summary>
    public int Number { get; init; }
    public DateTime Created { get; init; }
    public DateTime LastModified { get; init; }
    public DateTime FileLastModified { get; init; }
    public long SizeBytes { get; init; }
    public string Size { get; init; } = "";
    public Media Media { get; init; } = new();
    public BookMetadata Metadata { get; init; } = new();
    /// <summary>The caller's progress; null when unread (Komga emits <c>"readProgress": null</c>)</summary>
    public ReadProgress? ReadProgress { get; init; }
    public bool Deleted { get; init; }
    public string FileHash { get; init; } = "";
    public bool Oneshot { get; init; }
    /// <summary>
    /// StripWolf addition (after Komga's fields): the id of the thumbnail <c>GET .../thumbnail</c> serves now, null when the book has
    /// none. A client that adds it as <c>?v=</c> to the cover URL gets the cover as cacheable for a year (it changes with the id).
    /// </summary>
    public string? ThumbnailId { get; init; }

    /// <summary>
    /// StripWolf addition (after Komga's fields): the book's own file when the server stored a CBZ made from it (library option
    /// <c>convertToCbz</c>). Such a book is presented as that CBZ: <see cref="Media"/> and <see cref="SizeBytes"/> describe the CBZ, which
    /// is also what <c>GET books/{id}/file</c> sends by default. Null when the book is served as its own file.
    /// </summary>
    public BookOriginal? Original { get; init; }

    /// <summary>The book presented as the CBZ of <paramref name="cbzSize"/> bytes the server stored for its current file</summary>
    public Book AsStoredCbz(long cbzSize) => this with
    {
        SizeBytes = cbzSize,
        Size = ByteSize.Format(cbzSize),
        Media = Media with { MediaType = BookFormats.ZipMediaType, MediaProfile = MediaProfiles.Divina, Solid = false },
        Original = new BookOriginal(Media.MediaType, SizeBytes, Media.Solid),
    };
}

/// <summary>A book's own file, when the server serves a CBZ made from it (<see cref="Book.Original"/>)</summary>
/// <param name="MediaType">The file's media type (PDF, EPUB, RAR, ...)</param>
/// <param name="SizeBytes">The file's size</param>
/// <param name="Solid">True for a solid RAR or 7z archive</param>
public sealed record BookOriginal(string MediaType, long SizeBytes, bool Solid);

/// <summary>Komga's <c>Media</c>, including the computed <c>mediaProfile</c></summary>
public sealed record Media
{
    /// <summary>UNKNOWN, ERROR, READY, UNSUPPORTED or OUTDATED</summary>
    public string Status { get; init; } = "UNKNOWN";
    public string MediaType { get; init; } = "";
    public int PagesCount { get; init; }
    public string Comment { get; init; } = "";
    public bool EpubDivinaCompatible { get; init; }
    public bool EpubIsKepub { get; init; }
    /// <summary>DIVINA, PDF, EPUB or "" (derived from <see cref="MediaType"/>, see <see cref="MediaProfiles"/>)</summary>
    public string MediaProfile { get; init; } = "";

    /// <summary>
    /// StripWolf addition for PDF and EPUB: <c>COMIC</c> (image pages), <c>TEXT</c> (a text book: an EPUB is download only, a PDF is
    /// still readable page by page) or <c>UNKNOWN</c>; null for comic archives and before the analysis
    /// </summary>
    public string? ContentKind { get; init; }

    /// <summary>
    /// StripWolf addition: true for a solid RAR or 7z archive (a page can only be decompressed after every page before it; the server
    /// converts such books to CBZ, see <c>GET /api/stripwolf/v1/books/{id}/conversion</c>); false for every other book
    /// </summary>
    public bool Solid { get; init; }
}

/// <summary>Komga's <c>BookMetadata</c>, plus the StripWolf addition <see cref="ComicInfo"/> (last)</summary>
public sealed record BookMetadata
{
    public string Title { get; init; } = "";
    public bool TitleLock { get; init; }
    public string Summary { get; init; } = "";
    public bool SummaryLock { get; init; }
    public string Number { get; init; } = "";
    public bool NumberLock { get; init; }
    public float NumberSort { get; init; }
    public bool NumberSortLock { get; init; }
    public DateOnly? ReleaseDate { get; init; }
    public bool ReleaseDateLock { get; init; }
    public IReadOnlyList<Author> Authors { get; init; } = [];
    public bool AuthorsLock { get; init; }
    public IReadOnlyList<NotableEntity> NotableEntities { get; init; } = [];
    public bool NotableEntitiesLock { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public bool TagsLock { get; init; }
    public string Isbn { get; init; } = "";
    public bool IsbnLock { get; init; }
    public IReadOnlyList<WebLink> Links { get; init; } = [];
    public bool LinksLock { get; init; }
    public DateTime Created { get; init; }
    public DateTime LastModified { get; init; }

    /// <summary>
    /// StripWolf addition: the ComicInfo.xml values Komga does not keep, read-only (changed by a rescan or metadata refresh only).
    /// Null when the book's file has no ComicInfo.xml (or the library does not import it). See docs/comicinfo.md.
    /// </summary>
    public BookComicInfo? ComicInfo { get; init; }

    /// <summary>
    /// StripWolf addition: where <see cref="Isbn"/> came from, one of <see cref="IsbnSources"/> (<c>COMICINFO</c>: the file's
    /// ComicInfo.xml or EPUB metadata, <c>BARCODE</c>: read from the barcode on the last page, <c>OCR</c>: read by text recognition on the imprint
    /// page, <c>USER</c>: edited, <c>MATCHED</c>: picked from a catalogue search); null without an ISBN
    /// </summary>
    public string? IsbnSource { get; init; }

    /// <summary>
    /// StripWolf addition: the book's other ISBNs (ISBN-13), found beside <see cref="Isbn"/>: the OCR read several on the imprint
    /// page, such as a digital album's print and PDF edition. Read-only; the catalogue lookup tries them too, and the duplicates match
    /// them (docs/isbn-lookup.md, "Several ISBNs")
    /// </summary>
    public IReadOnlyList<string> OtherIsbns { get; init; } = [];
    /// <summary>
    /// StripWolf addition: the book's own reading direction (<c>LEFT_TO_RIGHT</c>, <c>RIGHT_TO_LEFT</c>, <c>VERTICAL</c>, <c>WEBTOON</c>),
    /// from its file (ComicInfo <c>Manga</c>, an EPUB's <c>page-progression-direction</c>) or edited; "" when the book has none and the
    /// series' <c>readingDirection</c> applies
    /// </summary>
    public string ReadingDirection { get; init; } = "";
    public bool ReadingDirectionLock { get; init; }

    /// <summary>
    /// StripWolf addition: the publisher of this book, from its file (ComicInfo <c>Publisher</c>), a catalogue or edited; "" when the
    /// book has none of its own. A series can change its publisher: the book's own applies, unless only the series' was edited
    /// (<c>publisherLock</c>); without one the series' <c>publisher</c> applies (docs/comicinfo.md, "Publisher")
    /// </summary>
    public string Publisher { get; init; } = "";
    public bool PublisherLock { get; init; }
}

/// <summary>Values of <see cref="BookMetadata.IsbnSource"/> (stored in <c>book_metadata.isbn_source</c>)</summary>
public static class IsbnSources
{
    /// <summary>The GTIN of the file's ComicInfo.xml, or the ISBN of an EPUB's metadata</summary>
    public const string ComicInfo = "COMICINFO";

    /// <summary>Read from the EAN-13 barcode on the book's last page (library option <c>importBarcodeIsbn</c>)</summary>
    public const string Barcode = "BARCODE";

    /// <summary>Read by text recognition (OCR) on the book's imprint page (library option <c>importOcrIsbn</c>)</summary>
    public const string Ocr = "OCR";

    /// <summary>Set by a metadata edit</summary>
    public const string User = "USER";

    /// <summary>
    /// Picked by a person from a catalogue search by title ("Fetch details", docs/isbn-lookup.md): an edition of the right album, not
    /// necessarily the printing in hand, so a barcode or OCR read replaces it
    /// </summary>
    public const string Matched = "MATCHED";
}

/// <summary>
/// StripWolf addition to <see cref="BookMetadata"/>: ComicInfo.xml values as written in the file (trimmed, bounded in length);
/// absent elements are null (lists: empty). Values Komga already maps (title, number, summary, dates, authors, tags, links, ISBN,
/// and the series fields) stay where Komga has them.
/// </summary>
public sealed record BookComicInfo
{
    /// <summary><c>Series</c> as written (the series title may differ: other books, the volume rule, manual edits)</summary>
    public string? Series { get; init; }
    public int? Volume { get; init; }
    public int? Count { get; init; }
    public string? AlternateSeries { get; init; }
    public string? AlternateNumber { get; init; }
    public int? AlternateCount { get; init; }
    /// <summary><c>StoryArc</c> as written (comma separated arcs; the read lists are made from it)</summary>
    public string? StoryArc { get; init; }
    public string? StoryArcNumber { get; init; }
    /// <summary><c>SeriesGroup</c> as written (comma separated; the collections are made from it)</summary>
    public string? SeriesGroup { get; init; }
    public string? Imprint { get; init; }
    public string? Format { get; init; }
    public string? Notes { get; init; }
    public string? ScanInformation { get; init; }
    public string? Review { get; init; }
    /// <summary>0 to 5 (out-of-range values are dropped)</summary>
    public decimal? CommunityRating { get; init; }
    /// <summary><c>Yes</c>, <c>No</c> or <c>Unknown</c></summary>
    public string? BlackAndWhite { get; init; }
    /// <summary><c>Yes</c>, <c>No</c>, <c>YesAndRightToLeft</c> or <c>Unknown</c> (the series reading direction is derived from it)</summary>
    public string? Manga { get; init; }
    /// <summary><c>AgeRating</c> as written (the series age rating is the minimum age derived from it)</summary>
    public string? AgeRating { get; init; }
    /// <summary><c>LanguageISO</c> as written</summary>
    public string? LanguageIso { get; init; }
    /// <summary><c>GTIN</c> as written (<c>isbn</c> holds it only when it is a valid ISBN)</summary>
    public string? Gtin { get; init; }
    public IReadOnlyList<string> Characters { get; init; } = [];
    public IReadOnlyList<string> Teams { get; init; } = [];
    public IReadOnlyList<string> Locations { get; init; } = [];
    public string? MainCharacterOrTeam { get; init; }
    /// <summary><c>PageCount</c> as declared in the file (<c>media.pagesCount</c> is what the server counted)</summary>
    public int? PageCount { get; init; }
}

/// <summary>Komga's <c>ReadProgress</c>; <see cref="Page"/> is 1-based</summary>
public sealed record ReadProgress
{
    public int Page { get; init; }
    public bool Completed { get; init; }
    public DateTime ReadDate { get; init; }
    public DateTime Created { get; init; }
    public DateTime LastModified { get; init; }
    public string DeviceId { get; init; } = "";
    public string DeviceName { get; init; } = "";
}

/// <summary>
/// Body of <c>PATCH /api/v1/books/{id}/read-progress</c>. Valid when <see cref="Page"/> is set or <see cref="Completed"/> is true
/// (Komga: "page must be specified if completed is false or null"), see <see cref="IsValid"/>.
/// </summary>
public sealed record ReadProgressRequest(int? Page, bool? Completed)
{
    public bool IsValid() => (Page is { } p && p > 0) || (Page is null && Completed == true);
}

/// <summary>
/// One page of a book (<c>GET /api/v1/books/{id}/pages</c>). <see cref="Number"/> is 1-based.
/// Komga sends null width/height/sizeBytes when unknown; the StripWolf client cannot read null there, so this server sends 0
/// (and <c>"0 B"</c>) instead. <see cref="Type"/>, <see cref="DoublePage"/> and <see cref="Bookmark"/> are StripWolf additions
/// from ComicInfo.xml's <c>Pages</c> list.
/// </summary>
public sealed record PageDetails
{
    public int Number { get; init; }
    public string FileName { get; init; } = "";
    public string MediaType { get; init; } = "";
    public int Width { get; init; }
    public int Height { get; init; }
    public long SizeBytes { get; init; }
    public string Size { get; init; } = "";
    /// <summary>ComicInfo page types separated by spaces (FrontCover, InnerCover, Roundup, Story, Advertisement, Editorial, Letters, Preview, BackCover, Other, Deleted), null when not stated</summary>
    public string? Type { get; init; }
    /// <summary>ComicInfo declares the page a double-page spread</summary>
    public bool DoublePage { get; init; }
    /// <summary>ComicInfo bookmark text, null when none</summary>
    public string? Bookmark { get; init; }
    /// <summary>
    /// Readers skip the page like a ComicInfo <c>Deleted</c> page: an admin marked its image as a repeated page (a scanner's credit
    /// page) in a library with <c>hashPages</c>. The file is unchanged and the page keeps its number. Never set on every page of a book.
    /// </summary>
    public bool Skip { get; init; }
}

/// <summary>Komga's media profiles, derived from a media type</summary>
public static class MediaProfiles
{
    public const string Divina = "DIVINA";
    public const string Pdf = "PDF";
    public const string Epub = "EPUB";

    /// <summary>Media types of comic archives (Komga's types plus the ones this server's analyzer may report)</summary>
    public static readonly IReadOnlyList<string> DivinaMediaTypes =
    [
        "application/zip",
        "application/x-rar-compressed",
        "application/x-rar-compressed; version=4",
        "application/x-rar-compressed; version=5",
        "application/vnd.comicbook+zip",
        "application/vnd.comicbook-rar",
        "application/x-cbz",
        "application/x-cbr",
        "application/x-cb7",
        "application/x-cbt",
        "application/x-7z-compressed",
        "application/x-tar",
        // a standalone ACBF document (StripWolf: its embedded images are the pages)
        "application/x-acbf+xml",
    ];

    public static readonly IReadOnlyList<string> PdfMediaTypes = ["application/pdf"];

    public static readonly IReadOnlyList<string> EpubMediaTypes = ["application/epub+zip"];

    /// <summary>The profile of a media type, "" when unknown (as Komga)</summary>
    public static string FromMediaType(string? mediaType)
    {
        if (string.IsNullOrEmpty(mediaType))
        {
            return "";
        }
        if (Contains(DivinaMediaTypes, mediaType)) return Divina;
        if (Contains(PdfMediaTypes, mediaType)) return Pdf;
        if (Contains(EpubMediaTypes, mediaType)) return Epub;
        return "";
    }

    /// <summary>The media types of a profile (for the <c>mediaProfile</c> search condition)</summary>
    public static IReadOnlyList<string> MediaTypesOf(string profile) => profile switch
    {
        Divina => DivinaMediaTypes,
        Pdf => PdfMediaTypes,
        Epub => EpubMediaTypes,
        _ => [],
    };

    private static bool Contains(IReadOnlyList<string> list, string value)
    {
        foreach (var item in list)
        {
            if (string.Equals(item, value, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }
}
