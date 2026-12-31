namespace StripWolf.Server.Domain.Search;

/// <summary>What a search request filters: <c>POST /api/v1/series/list</c> or <c>POST /api/v1/books/list</c></summary>
public enum SearchTarget
{
    Series,
    Book,
}

/// <summary>The leaf conditions of Komga's <c>SearchCondition</c> (JSON names in <see cref="SearchFields"/>)</summary>
public enum SearchField
{
    LibraryId,
    CollectionId,
    ReadListId,
    SeriesId,
    Deleted,
    Complete,
    OneShot,
    Title,
    TitleSort,
    ReleaseDate,
    NumberSort,
    Tag,
    SharingLabel,
    Publisher,
    Language,
    Genre,
    AgeRating,
    ReadStatus,
    MediaStatus,
    SeriesStatus,
    MediaProfile,
    Author,
    NotableEntity,
    Poster,

    // StripWolf extensions (books only), from ComicInfo.xml
    Character,
    Team,
    Location,
    PageType,

    // StripWolf extensions (books only) for the advanced book search: file, ISBN, media and flags (docs/book-search.md)
    FileName,
    FilePath,
    AuthorName,
    ComicInfo,
    Isbn,
    IsbnSource,
    Barcode,
    IsbnLookup,
    Upc,
    PageCount,
    PageWidth,
    PageHeight,
    FileSize,
    FileFormat,
    Manga,
    BlackAndWhite,
    Solid,
    Converted,
    OriginalReplaced,
    Uploaded,
    DoublePage,
    Panels,
    CreatedDate,

    // StripWolf extension (series and books): on a shelf; the API resolves the id into a ShelfCondition before the search runs
    ShelfId,

    // StripWolf extension (series): lies directly in this folder of its library ("" for the top)
    Folder,
}

/// <summary>Komga's <c>SearchOperator</c>s (JSON names in <see cref="SearchFields"/>)</summary>
public enum SearchOperator
{
    Is,
    IsNot,
    Contains,
    DoesNotContain,
    BeginsWith,
    DoesNotBeginWith,
    EndsWith,
    DoesNotEndWith,
    GreaterThan,
    LessThan,
    Before,
    After,
    IsInTheLast,
    IsNotInTheLast,
    IsNull,
    IsNotNull,
    IsTrue,
    IsFalse,
}

/// <summary>A parsed search request: an optional condition tree and an optional full-text query</summary>
public sealed record SearchRequest(SearchCondition? Condition, string? FullTextSearch)
{
    public static SearchRequest Empty { get; } = new(null, null);
}

/// <summary>A node of the condition tree</summary>
public abstract record SearchCondition;

/// <summary><c>{"allOf": [...]}</c>: all must match (an empty list matches everything)</summary>
public sealed record AllOfCondition(IReadOnlyList<SearchCondition> Conditions) : SearchCondition;

/// <summary><c>{"anyOf": [...]}</c>: one must match (an empty list matches everything, as Komga's <c>noCondition</c>)</summary>
public sealed record AnyOfCondition(IReadOnlyList<SearchCondition> Conditions) : SearchCondition;

/// <summary>
/// String-valued leaves: ids (libraryId, seriesId, ...), title/titleSort (all string operators), tag/genre/sharingLabel
/// (also isNull/isNotNull, then <see cref="Value"/> is null), publisher/language, and the enum-valued readStatus,
/// mediaStatus, seriesStatus, mediaProfile (value normalized to upper case and validated). StripWolf extensions for books:
/// character/team/location (like tag) and pageType (is/isNot, value normalized to the ComicInfo spelling, e.g. <c>FrontCover</c>);
/// fileName/filePath/authorName (all string operators), isbn and upc (all string operators plus isNull/isNotNull), and the enum-valued
/// isbnSource, barcode, isbnLookup and fileFormat.
/// </summary>
public sealed record StringCondition(SearchField Field, SearchOperator Operator, string? Value) : SearchCondition;

/// <summary>
/// deleted, complete, oneShot: <c>isTrue</c>/<c>isFalse</c>; StripWolf book extensions comicInfo, manga, blackAndWhite, solid,
/// converted, uploaded, doublePage
/// </summary>
public sealed record BooleanCondition(SearchField Field, bool Value) : SearchCondition;

/// <summary>numberSort (float) and ageRating (int; also isNull/isNotNull); StripWolf book extensions pageCount, pageWidth, pageHeight, fileSize (whole numbers)</summary>
public sealed record NumericCondition(SearchField Field, SearchOperator Operator, double? Value) : SearchCondition;

/// <summary>
/// releaseDate: before/after (<see cref="DateTime"/>), isInTheLast/isNotInTheLast (<see cref="Duration"/>), isNull/isNotNull, compared by
/// day. StripWolf book extension createdDate (when the book was added): the same without isNull/isNotNull, compared to the moment;
/// after includes the moment itself, so after and before split the books without a gap.
/// </summary>
public sealed record DateCondition(SearchField Field, SearchOperator Operator, DateTimeOffset? DateTime, TimeSpan? Duration) : SearchCondition;

/// <summary>author: is/isNot with an optional name and an optional role (both compared case-insensitively)</summary>
public sealed record AuthorCondition(SearchOperator Operator, string? Name, string? Role) : SearchCondition;

/// <summary>notableEntity: is/isNot with an optional name and kind (not stored by this server: <c>is</c> never matches)</summary>
public sealed record NotableEntityCondition(SearchOperator Operator, string? Name, string? Kind) : SearchCondition;

/// <summary>poster: is/isNot with an optional thumbnail type (GENERATED, SIDECAR, USER_UPLOADED) and selected flag</summary>
public sealed record PosterCondition(SearchOperator Operator, string? Type, bool? Selected) : SearchCondition;

/// <summary>
/// StripWolf: the series (of books: their series) on <paramref name="Shelf"/>, by its rule (is) or not on it (isNot). The API turns a
/// parsed <c>shelfId</c> into this with the shelves the caller may see: <paramref name="Shelf"/> null is a shelf that is unknown or not
/// visible to the caller, which nothing is on.
/// </summary>
public sealed record ShelfCondition(SearchOperator Operator, Shelf? Shelf) : SearchCondition;

/// <summary>The JSON names of fields and operators</summary>
public static class SearchFields
{
    public static string JsonName(SearchField field) => field switch
    {
        SearchField.LibraryId => "libraryId",
        SearchField.CollectionId => "collectionId",
        SearchField.ReadListId => "readListId",
        SearchField.SeriesId => "seriesId",
        SearchField.Deleted => "deleted",
        SearchField.Complete => "complete",
        SearchField.OneShot => "oneShot",
        SearchField.Title => "title",
        SearchField.TitleSort => "titleSort",
        SearchField.ReleaseDate => "releaseDate",
        SearchField.NumberSort => "numberSort",
        SearchField.Tag => "tag",
        SearchField.SharingLabel => "sharingLabel",
        SearchField.Publisher => "publisher",
        SearchField.Language => "language",
        SearchField.Genre => "genre",
        SearchField.AgeRating => "ageRating",
        SearchField.ReadStatus => "readStatus",
        SearchField.MediaStatus => "mediaStatus",
        SearchField.SeriesStatus => "seriesStatus",
        SearchField.MediaProfile => "mediaProfile",
        SearchField.Author => "author",
        SearchField.NotableEntity => "notableEntity",
        SearchField.Poster => "poster",
        SearchField.Character => "character",
        SearchField.Team => "team",
        SearchField.Location => "location",
        SearchField.PageType => "pageType",
        SearchField.FileName => "fileName",
        SearchField.FilePath => "filePath",
        SearchField.AuthorName => "authorName",
        SearchField.ComicInfo => "comicInfo",
        SearchField.Isbn => "isbn",
        SearchField.IsbnSource => "isbnSource",
        SearchField.Barcode => "barcode",
        SearchField.IsbnLookup => "isbnLookup",
        SearchField.Upc => "upc",
        SearchField.PageCount => "pageCount",
        SearchField.PageWidth => "pageWidth",
        SearchField.PageHeight => "pageHeight",
        SearchField.FileSize => "fileSize",
        SearchField.FileFormat => "fileFormat",
        SearchField.Manga => "manga",
        SearchField.BlackAndWhite => "blackAndWhite",
        SearchField.Solid => "solid",
        SearchField.Converted => "converted",
        SearchField.OriginalReplaced => "originalReplaced",
        SearchField.Uploaded => "uploaded",
        SearchField.DoublePage => "doublePage",
        SearchField.Panels => "panels",
        SearchField.CreatedDate => "createdDate",
        SearchField.ShelfId => "shelfId",
        SearchField.Folder => "folder",
        _ => throw new ArgumentOutOfRangeException(nameof(field)),
    };

    public static string JsonName(SearchOperator op) => op switch
    {
        SearchOperator.Is => "is",
        SearchOperator.IsNot => "isNot",
        SearchOperator.Contains => "contains",
        SearchOperator.DoesNotContain => "doesNotContain",
        SearchOperator.BeginsWith => "beginsWith",
        SearchOperator.DoesNotBeginWith => "doesNotBeginWith",
        SearchOperator.EndsWith => "endsWith",
        SearchOperator.DoesNotEndWith => "doesNotEndWith",
        SearchOperator.GreaterThan => "greaterThan",
        SearchOperator.LessThan => "lessThan",
        SearchOperator.Before => "before",
        SearchOperator.After => "after",
        SearchOperator.IsInTheLast => "isInTheLast",
        SearchOperator.IsNotInTheLast => "isNotInTheLast",
        SearchOperator.IsNull => "isNull",
        SearchOperator.IsNotNull => "isNotNull",
        SearchOperator.IsTrue => "isTrue",
        SearchOperator.IsFalse => "isFalse",
        _ => throw new ArgumentOutOfRangeException(nameof(op)),
    };

    public static bool TryParseOperator(string name, out SearchOperator op)
    {
        foreach (var candidate in Enum.GetValues<SearchOperator>())
        {
            if (string.Equals(JsonName(candidate), name, StringComparison.OrdinalIgnoreCase))
            {
                op = candidate;
                return true;
            }
        }
        op = default;
        return false;
    }
}

/// <summary>ComicInfo's page types (<c>ComicPageType</c>), as the <c>pageType</c> search condition and <c>PageDetails.type</c> spell them</summary>
public static class PageTypeNames
{
    public static IReadOnlyList<string> All { get; } =
        ["FrontCover", "InnerCover", "Roundup", "Story", "Advertisement", "Editorial", "Letters", "Preview", "BackCover", "Other", "Deleted"];

    /// <summary>The canonical spelling (case-insensitive match), or null for an unknown name</summary>
    public static string? Canonical(string? name)
    {
        foreach (var type in All)
        {
            if (string.Equals(type, name, StringComparison.OrdinalIgnoreCase))
            {
                return type;
            }
        }
        return null;
    }
}

/// <summary>The values of the StripWolf book conditions <c>fileFormat</c>, <c>isbnSource</c>, <c>barcode</c> and <c>isbnLookup</c></summary>
public static class BookSearchValues
{
    /// <summary><c>fileFormat</c>: the format of the book file, by its detected media type</summary>
    public static IReadOnlyList<string> FileFormats { get; } = ["CBZ", "CBR", "CB7", "CBT", "PDF", "EPUB", "ACBF"];

    /// <summary><c>isbnSource</c>: where the ISBN came from (<c>BookMetadata.isbnSource</c>)</summary>
    public static IReadOnlyList<string> IsbnSources { get; } = ["COMICINFO", "BARCODE", "OCR", "USER", "MATCHED"];

    /// <summary><c>barcode</c>: the result of the barcode search on the last page; NOT_SCANNED when it has not run</summary>
    public static IReadOnlyList<string> BarcodeResults { get; } = ["FOUND", "NONE", "FAILED", "NOT_SCANNED"];

    /// <summary>
    /// <c>isbnLookup</c>: the book's last catalogue lookup by ISBN. <c>FILLED</c>: it filled at least one field (catalogue links alone
    /// do not count); <c>NOTHING_FILLED</c>: a catalogue knew the ISBN but the details were already there; <c>NONE</c>: no catalogue
    /// knew it; <c>FAILED</c>: the catalogues could not be asked; <c>NOT_LOOKED_UP</c>: never looked up. Every book has exactly one.
    /// </summary>
    public static IReadOnlyList<string> IsbnLookupResults { get; } = ["FILLED", "NOTHING_FILLED", "NONE", "FAILED", "NOT_LOOKED_UP"];

    /// <summary>
    /// <c>panels</c> (docs/panels.md): <c>ACBF</c>: pages with panels from the comic's ACBF document; <c>REVIEWED</c>: at least one page
    /// with reviewed panels; <c>COMPLETE</c>: every page has reviewed panels; <c>DETECTED</c>: panels, none of them reviewed;
    /// <c>NONE</c>: no panels at all
    /// </summary>
    public static IReadOnlyList<string> PanelStates { get; } = ["ACBF", "REVIEWED", "COMPLETE", "DETECTED", "NONE"];

    /// <summary>The media types of a <c>fileFormat</c> value</summary>
    public static IReadOnlyList<string> MediaTypesOf(string fileFormat) => fileFormat switch
    {
        "CBZ" => ["application/zip", "application/vnd.comicbook+zip", "application/x-cbz"],
        "CBR" => ["application/x-rar-compressed", "application/x-rar-compressed; version=4", "application/x-rar-compressed; version=5",
            "application/vnd.comicbook-rar", "application/x-cbr"],
        "CB7" => ["application/x-7z-compressed", "application/x-cb7"],
        "CBT" => ["application/x-tar", "application/x-cbt"],
        "PDF" => MediaProfiles.PdfMediaTypes,
        "EPUB" => MediaProfiles.EpubMediaTypes,
        "ACBF" => ["application/x-acbf+xml"],
        _ => [],
    };
}
