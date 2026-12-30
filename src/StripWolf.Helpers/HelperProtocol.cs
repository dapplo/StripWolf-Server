using System.Text.Json.Serialization;

namespace StripWolf.Helpers;

/// <summary>
/// What a server and its helpers say to each other (docs/helpers.md) as JSON. A helper is the server program in its helper mode or the
/// StripWolf desktop app, of any release: what decides whether the two fit together are the <see cref="HelperVersions"/>, which every
/// request and answer of <c>helper/work</c> carries. A field may be added (readers skip what they do not know); any other change
/// raises <see cref="Version"/>, except in the versions themselves and in <see cref="HelperWorkAnswer.Refused"/>: a program of any
/// age must understand why it gets no work.
/// </summary>
public static class HelperProtocol
{
    /// <summary>Raised when a message changes so that an older program would misread it</summary>
    public const int Version = 1;

    /// <summary>The root of the endpoints a helper uses</summary>
    public const string Path = "/api/stripwolf/v1/helper";

    /// <summary>The largest <see cref="HelperWorkRequest"/> a server reads (the text lines of a few dozen books)</summary>
    public const int MaxRequestBytes = 16 * 1024 * 1024;

    /// <summary>The most books a helper holds at the same time</summary>
    public const int MaxBooks = 64;

    /// <summary>A helper that does not report for this long has stopped: its books go to others</summary>
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(3);

    /// <summary>How often a working helper reports at least</summary>
    public static readonly TimeSpan Report = TimeSpan.FromSeconds(30);
}

/// <summary>
/// The versions that decide what a search finds. A server takes results only from a helper with the same ones: it would store them as
/// its own.
/// </summary>
/// <param name="Protocol"><see cref="HelperProtocol.Version"/></param>
/// <param name="Barcode"><see cref="ISearchTools.BarcodeVersion"/></param>
/// <param name="Text"><see cref="ImprintPages.Version"/></param>
/// <param name="TextRead"><see cref="ImprintPages.ReadVersion"/></param>
/// <param name="TextPage"><see cref="StripWolf.Formats.Ocr.TextPage.Version"/></param>
public sealed record HelperVersions(int Protocol, int Barcode, int Text, int TextRead, int TextPage)
{
    /// <summary>The versions of this program</summary>
    public static HelperVersions Of(int barcode) => new(HelperProtocol.Version, barcode, ImprintPages.Version, ImprintPages.ReadVersion, StripWolf.Formats.Ocr.TextPage.Version);

    /// <summary>
    /// Whether a helper with these versions fits a server with <paramref name="server"/>, else which of the two is the older one. When
    /// each is older in something, the helper counts as the older one: updated, it is not older any more.
    /// </summary>
    public HelperFit Fits(HelperVersions server) => this == server ? HelperFit.Same
        : Protocol < server.Protocol || Barcode < server.Barcode || Text < server.Text || TextRead < server.TextRead || TextPage < server.TextPage ? HelperFit.HelperOlder
        : HelperFit.ServerOlder;
}

/// <summary>How the versions of a helper and its server compare (<see cref="HelperVersions.Fits"/>)</summary>
public enum HelperFit
{
    /// <summary>They find the same: the helper gets work</summary>
    Same,

    /// <summary>The helper needs an update</summary>
    HelperOlder,

    /// <summary>The server needs an update</summary>
    ServerOlder,
}

/// <summary>Body of <c>POST helper/pair</c>: the code the admin page shows, and a name for this computer</summary>
public sealed record HelperPairRequest(string? Code, string? Name);

/// <summary>The answer: the key of the new helper (only here)</summary>
public sealed record HelperPairAnswer(string Id, string Key, string ServerName, string ServerVersion);

/// <summary>A folder of a library as the server sees it</summary>
public sealed record HelperFolder(string Library, string Path)
{
    /// <summary>
    /// A few files in it, so a helper notices that another folder was chosen for it; empty when it has none, null from an older server
    /// </summary>
    public HelperFile[]? Samples { get; init; }
}

/// <summary>Answer of <c>GET helper/folders</c>: the folders whose place on the helper's computer it needs to know</summary>
public sealed record HelperFolders(HelperFolder[] Folders);

/// <summary>
/// Body of <c>POST helper/work</c>, the one request a helper repeats: hands in results, says which books it still works on, and asks
/// for more
/// </summary>
/// <param name="Versions">The helper's versions</param>
/// <param name="Program">Its program version, for the admin page</param>
/// <param name="CanReadText">Whether the text recognition runs on that computer</param>
/// <param name="Wanted">How many more books it wants (0: none, it only reports)</param>
/// <param name="Holding">The books it works on; the server gives every other one it had to someone else</param>
/// <param name="Libraries">The libraries whose <see cref="HelperLibrary"/> it has</param>
/// <param name="Results">The books it finished</param>
public sealed record HelperWorkRequest(HelperVersions? Versions, string? Program, bool CanReadText, int Wanted, string[]? Holding, string[]? Libraries, HelperResult[]? Results);

/// <summary>The answer to a <see cref="HelperWorkRequest"/></summary>
/// <param name="Refused">One of <see cref="HelperRefusals"/>, null when the helper may work</param>
/// <param name="Versions">The server's versions</param>
/// <param name="Program">The server's program version</param>
/// <param name="Books">Books to search</param>
/// <param name="Libraries">What the helper needs to know about their libraries, when it does not have it or it changed</param>
/// <param name="Taken">Books the helper named as held that the server gave to someone else meanwhile (it did not report in time, or the
/// server restarted): it stops working on them, their results would not be taken</param>
/// <param name="WaitSeconds">When it got fewer books than it wanted: how long to wait before asking again</param>
/// <param name="Waiting">How much there is to do, for the helper's page: the libraries in the order they are searched. Null while the server has not counted yet, and from an older server</param>
/// <param name="Paused">An admin paused the background work of the server: no books until it goes on</param>
/// <param name="Converting">The server converts books to CBZ, which read the same disks: no books until that is done. False from an older server</param>
public sealed record HelperWorkAnswer(string? Refused, HelperVersions Versions, string Program, HelperBook[] Books, HelperLibrary[] Libraries, string[] Taken,
    int WaitSeconds, HelperWaiting[]? Waiting = null, bool Paused = false, bool Converting = false);

/// <summary>The books of a library that wait for a search, the ones helpers have now included</summary>
/// <param name="Id">The library</param>
/// <param name="Name">Its name</param>
/// <param name="Barcodes">Books not searched for a barcode yet; one without gets its text read in the same go</param>
/// <param name="Texts">Books of which only the text is left to read</param>
public sealed record HelperWaiting(string Id, string Name, int Barcodes, int Texts);

/// <summary>Why a server gives a helper no work at all</summary>
public static class HelperRefusals
{
    /// <summary>The two programs have different <see cref="HelperVersions"/>: one of them needs an update</summary>
    public const string Version = "VERSION";
}

/// <summary>What the search of a library's books needs besides the books</summary>
/// <param name="Id">The library</param>
/// <param name="Finds">Where its ISBNs were found so far (<see cref="ImprintPageOrder.From"/>)</param>
/// <param name="KnownUpcs">Its series codes (<see cref="StripWolf.Formats.Ocr.KnownUpcs"/>)</param>
/// <param name="MaxTextPages">How many text pages the server reads of a book at most</param>
/// <param name="DetectionSide">The long edge, in pixels, at which the server's text detection looks at a page</param>
public sealed record HelperLibrary(string Id, HelperFind[] Finds, string[] KnownUpcs, int MaxTextPages, int DetectionSide);

/// <summary>ISBNs found on page <paramref name="Page"/> of books with <paramref name="PageCount"/> pages</summary>
public sealed record HelperFind(int Page, int PageCount, int Count);

/// <summary>A file as the server knows it: the helper reads its own copy of it only when size and time are the same</summary>
public sealed record HelperFile(string Path, long Size, DateTime Modified);

/// <summary>A book to search, in one go: first for its barcode, then its text when no code was found</summary>
/// <param name="Id">The book</param>
/// <param name="LibraryId">Its library</param>
/// <param name="Barcode">Search for a barcode</param>
/// <param name="Text">Read the text (after a barcode search only when that found no code)</param>
/// <param name="File">Its file</param>
/// <param name="Converted">The CBZ made from it, when the server has one and it is quicker to read</param>
/// <param name="MediaType">The file's media type</param>
/// <param name="Solid">The file can only be read from its start</param>
/// <param name="Pages">Every page, in page order</param>
/// <param name="Kept">The pages earlier text searches kept</param>
/// <param name="UnreadBarcodePage">From an earlier barcode search: <see cref="TextSearchBook.UnreadBarcodePage"/></param>
/// <param name="HasBarcode">From an earlier barcode search: <see cref="TextSearchBook.HasBarcode"/></param>
public sealed record HelperBook(string Id, string LibraryId, bool Barcode, bool Text, HelperFile File, HelperFile? Converted, string MediaType, bool Solid,
    HelperBookPage[] Pages, KeptPageValue[]? Kept, int? UnreadBarcodePage, bool HasBarcode)
{
    /// <summary>
    /// The pages can only be had by reading the file from its start (a solid RAR or 7z archive, an ACBF document): one page costs as
    /// much as all before it
    /// </summary>
    public bool IsSequential => (Solid && (MediaType.StartsWith("application/x-rar-compressed", StringComparison.OrdinalIgnoreCase)
        || MediaType.StartsWith("application/x-7z-compressed", StringComparison.OrdinalIgnoreCase))) || MediaType == "application/x-acbf+xml";
}

/// <summary>A page of a <see cref="HelperBook"/></summary>
/// <param name="Number">Its 1-based number</param>
/// <param name="FileName">Its archive entry when the server keeps it, else "": then <paramref name="Crc32"/> and <paramref name="FileSize"/> say which entry it is</param>
/// <param name="MediaType">The image's media type</param>
/// <param name="Width">In pixels, null when the server does not know</param>
/// <param name="Height">In pixels, null when the server does not know</param>
/// <param name="FileSize">The bytes of the image</param>
/// <param name="PageType">ComicInfo's page types, space separated</param>
/// <param name="DoublePage">ComicInfo says that it is a double page</param>
/// <param name="Bookmark">ComicInfo's bookmark</param>
/// <param name="Skip">A repeated page (an advertisement, a scanner's page)</param>
/// <param name="Crc32">The checksum of the entry in the archive</param>
public sealed record HelperBookPage(int Number, string FileName, string MediaType, int? Width, int? Height, long? FileSize,
    string? PageType = null, bool DoublePage = false, string? Bookmark = null, bool Skip = false, uint? Crc32 = null)
{
    /// <summary>What the searches choose their pages by</summary>
    public BookPageShape Shape => new(Width, Height, PageType, Skip);
}

/// <summary>A finished book</summary>
/// <param name="BookId">The book</param>
/// <param name="Barcode">The result of the barcode search, null when it was not asked for</param>
/// <param name="UnreadBarcodePage"><see cref="BarcodeScan.UnreadPage"/></param>
/// <param name="Text">The result of the text search, null when there was none</param>
/// <param name="Unreadable">The helper cannot get at the book's pages: the server has to search it itself</param>
public sealed record HelperResult(string BookId, BarcodeValue? Barcode = null, int? UnreadBarcodePage = null, OcrValue? Text = null, bool Unreadable = false);

/// <summary>Source-generated JSON of the messages</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    IgnoreReadOnlyProperties = true)]
[JsonSerializable(typeof(HelperPairRequest))]
[JsonSerializable(typeof(HelperPairAnswer))]
[JsonSerializable(typeof(HelperFolders))]
[JsonSerializable(typeof(HelperWorkRequest))]
[JsonSerializable(typeof(HelperWorkAnswer))]
public sealed partial class HelperJsonContext : JsonSerializerContext;
