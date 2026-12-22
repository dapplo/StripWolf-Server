namespace StripWolf.Server.Application.ComicFiles;

/// <summary>The analysis state of a book, named like Komga's <c>Media.Status</c>.</summary>
public enum MediaStatus
{
    /// <summary>Not analyzed yet.</summary>
    Unknown,

    /// <summary>The analysis failed (damaged file, no pages, ...).</summary>
    Error,

    /// <summary>Analyzed; pages are available.</summary>
    Ready,

    /// <summary>The format (or a feature such as encryption) is not supported; the file can still be downloaded.</summary>
    Unsupported,

    /// <summary>Analyzed by an older version; needs a new analysis.</summary>
    Outdated,
}

/// <summary>Komga's names and comment codes for media analysis.</summary>
public static class MediaStatusNames
{
    /// <summary>The Komga API name of a status: UNKNOWN, ERROR, READY, UNSUPPORTED, OUTDATED.</summary>
    public static string ToKomgaName(this MediaStatus status) => status switch
    {
        MediaStatus.Error => "ERROR",
        MediaStatus.Ready => "READY",
        MediaStatus.Unsupported => "UNSUPPORTED",
        MediaStatus.Outdated => "OUTDATED",
        _ => "UNKNOWN",
    };
}

/// <summary>
/// The comment codes Komga stores in <c>Media.comment</c> (its web UI translates them). StripWolf Server uses the same codes so
/// Komga clients show a sensible message.
/// </summary>
public static class MediaComments
{
    /// <summary>File could not be accessed during analysis.</summary>
    public const string AccessDenied = "ERR_1000";

    /// <summary>Media type is not supported.</summary>
    public const string UnsupportedMediaType = "ERR_1001";

    /// <summary>Encrypted archives are not supported (Komga: "Encrypted RAR archives are not supported").</summary>
    public const string Encrypted = "ERR_1002";

    /// <summary>Multi-volume RAR archives are not supported.</summary>
    public const string MultiVolume = "ERR_1004";

    /// <summary>Unknown error while analyzing book.</summary>
    public const string UnknownError = "ERR_1005";

    /// <summary>Book does not contain any page.</summary>
    public const string NoPages = "ERR_1006";

    /// <summary>Some entries could not be analyzed; Komga appends the names: <c>ERR_1007 [a.jpg, b.jpg]</c>.</summary>
    public const string SomeEntriesFailed = "ERR_1007";

    /// <summary>Unknown error while getting book's entries (damaged archive, limits exceeded).</summary>
    public const string EntriesError = "ERR_1008";

    /// <summary>File not found.</summary>
    public const string FileNotFound = "ERR_1018";

    /// <summary>EPUB file has wrong media type.</summary>
    public const string EpubWrongMediaType = "ERR_1032";
}

/// <summary>A page of a book: an image entry of the archive (or of an EPUB's spine), or a page of a PDF.</summary>
/// <param name="Number">1-based page number in natural order (spine order for EPUB, document order for PDF).</param>
/// <param name="FileName">The archive entry name (untrusted text, never a file-system path); empty for PDF pages.</param>
/// <param name="MediaType">The media type sniffed from the content (e.g. <c>image/jpeg</c>).</param>
/// <param name="Width">Width in pixels, when dimensions were analyzed and could be read.</param>
/// <param name="Height">Height in pixels, when dimensions were analyzed and could be read.</param>
/// <param name="Size">Uncompressed size in bytes, as declared by the archive.</param>
/// <param name="Crc32">The CRC-32 the archive declares for the entry (<see cref="ComicArchiveEntry.Crc32"/>), null when unknown.</param>
public sealed record BookPage(int Number, string FileName, string MediaType, int? Width, int? Height, long Size, uint? Crc32 = null)
{
    /// <summary>What finds the back cover among the book's pages (<see cref="StripWolf.Formats.Images.BookCovers.BackCoverCandidates"/>)</summary>
    public StripWolf.Formats.Images.BookPageShape Shape => new(Width, Height);
}

/// <summary>A non-page file inside a book (Komga's <c>MediaFile</c>), e.g. ComicInfo.xml.</summary>
/// <param name="FileName">The archive entry name.</param>
/// <param name="MediaType">A media type guessed from the extension, or null.</param>
/// <param name="Size">Uncompressed size in bytes, as declared by the archive.</param>
public sealed record BookMediaFile(string FileName, string? MediaType, long Size);

/// <summary>Settings of <c>BookAnalyzer</c>.</summary>
public sealed class BookAnalysisOptions
{
    /// <summary>The defaults.</summary>
    public static BookAnalysisOptions Default { get; } = new();

    /// <summary>Read the width and height of every page (from the image headers only, nothing is decoded). Komga's default is on.</summary>
    public bool AnalyzeDimensions { get; init; } = true;

    /// <summary>Archive bounds (entry count, entry size).</summary>
    public ArchiveLimits Limits { get; init; } = ArchiveLimits.Default;

    /// <summary>A larger ComicInfo.xml is ignored.</summary>
    public int MaxComicInfoBytes { get; init; } = ComicInfoLimits.DefaultMaxBytes;

    /// <summary>A larger ACBF document inside an archive is ignored.</summary>
    public int MaxAcbfBytes { get; init; } = ComicInfoLimits.AcbfDefaultMaxBytes;

    /// <summary>
    /// The PDF service: PDFs get their page count, page sizes and content kind from it. Without it (or without the native PDFium
    /// library) PDFs are UNSUPPORTED (download only).
    /// </summary>
    public IPdfRenderer? Pdf { get; init; }
}

/// <summary>The result of <c>BookAnalyzer.Analyze</c>. Never null; failures are expressed by <see cref="Status"/>.</summary>
public sealed class BookAnalysis
{
    /// <summary>The detected format, or null when the content is not a supported book.</summary>
    public BookFormat? Format { get; init; }

    /// <summary>Komga's media type string (e.g. <c>application/zip</c>); <c>application/octet-stream</c> when unknown, null when the file could not be read.</summary>
    public string? MediaType { get; init; }

    /// <summary>The analysis outcome.</summary>
    public MediaStatus Status { get; init; }

    /// <summary>Komga's comment code (see <see cref="MediaComments"/>), or null.</summary>
    public string? Comment { get; init; }

    /// <summary>An English diagnostic for the log (not for API responses: it may contain entry names or exception messages).</summary>
    public string? Detail { get; init; }

    /// <summary>The pages in natural order (empty unless <see cref="Status"/> is <see cref="MediaStatus.Ready"/>).</summary>
    public IReadOnlyList<BookPage> Pages { get; init; } = [];

    /// <summary>The other (non-page, non-junk) files of the archive.</summary>
    public IReadOnlyList<BookMediaFile> Files { get; init; } = [];

    /// <summary>
    /// The parsed ComicInfo.xml, or null when there is none or it could not be parsed. Without a ComicInfo.xml, the metadata of an ACBF
    /// document (a standalone .acbf, or an .acbf inside the archive) mapped to ComicInfo (<see cref="Acbf"/> is set then).
    /// </summary>
    public ComicInfo? ComicInfo { get; init; }

    /// <summary>The entry name the ComicInfo was read from (null when it came from ACBF).</summary>
    public string? ComicInfoEntryName { get; init; }

    /// <summary>The ACBF document <see cref="ComicInfo"/> was mapped from (and the page order taken from), or null.</summary>
    public AcbfDocument? Acbf { get; init; }

    /// <summary>The entry name of the ACBF document inside the archive; null for a standalone .acbf and without ACBF.</summary>
    public string? AcbfEntryName { get; init; }

    /// <summary>
    /// The panel frames of an ACBF document (inside the archive, with or without a ComicInfo.xml, or a standalone .acbf), one entry per
    /// page of <see cref="Pages"/> (empty for a page the document gives no frames); null when the book has no ACBF document with frames.
    /// In pixels of the page image, in the document's order (docs/panels.md).
    /// </summary>
    public IReadOnlyList<IReadOnlyList<AcbfFrame>>? PageFrames { get; init; }

    /// <summary>For PDF and EPUB: comic (image pages), text book or unknown; null for comic archives</summary>
    public BookContentKind? ContentKind { get; init; }

    /// <summary>The PDF analysis (pages sizes, document information, outline), for PDFs</summary>
    public PdfDocumentInfo? Pdf { get; init; }

    /// <summary>The EPUB package (metadata, cover, spine), for EPUBs whose structure could be read</summary>
    public EpubPackage? Epub { get; init; }

    /// <summary>The entry the cover is made from when it is not a page (the cover image of a text EPUB)</summary>
    public string? CoverEntryName { get; init; }

    /// <summary>
    /// True for solid RAR (RAR4 and RAR5) and solid 7-Zip archives, and for standalone ACBF documents: a page can only be read after
    /// everything before it, so such books are converted to CBZ (see <see cref="IComicArchive.IsSolid"/>). False for every other format.
    /// </summary>
    public bool IsSolid { get; init; }
}
