namespace StripWolf.Server.Domain;

/// <summary>
/// Why a file is on the ignored files list (<c>GET /api/stripwolf/v1/ignored</c>). <see cref="TextBook"/> and
/// <see cref="IgnoredByAdmin"/> keep the file out of the catalogue; the other reasons only list it for the admin (the book stays
/// in the catalogue, as in Komga, which shows unreadable books with their media status).
/// </summary>
public static class IgnoredReasons
{
    /// <summary>A text PDF or EPUB (<c>contentKind</c> TEXT) in a library without <c>includeTextBooks</c></summary>
    public const string TextBook = "TEXT_BOOK";

    /// <summary>Listed only: analysis failed (media status ERROR): damaged, unreadable, no pages, missing</summary>
    public const string Unreadable = "UNREADABLE";

    /// <summary>Listed only: an encrypted archive or PDF</summary>
    public const string Encrypted = "ENCRYPTED";

    /// <summary>Listed only: media status UNSUPPORTED (a format or variant the server cannot read)</summary>
    public const string Unsupported = "UNSUPPORTED";

    /// <summary>
    /// Listed only: the book can be read, but some of its pages are damaged (found by the analysis, or when a page was read
    /// completely) or its archive ends too early
    /// </summary>
    public const string DamagedPages = "DAMAGED_PAGES";

    /// <summary>An admin put the file on the list (<c>POST /api/stripwolf/v1/books/{id}/ignore</c>)</summary>
    public const string IgnoredByAdmin = "IGNORED_BY_ADMIN";

    /// <summary>Listed only: a PDF/EPUB the server could not classify (<c>contentKind</c> UNKNOWN); it stays in the catalogue</summary>
    public const string NeedsALook = "NEEDS_A_LOOK";

    /// <summary>Listed only: an admin decided to treat the file as a comic (<c>POST .../include</c>); it is in the catalogue</summary>
    public const string Included = "INCLUDED";

    public static readonly IReadOnlyList<string> All = [TextBook, IgnoredByAdmin, NeedsALook, Unreadable, DamagedPages, Encrypted, Unsupported, Included];

    /// <summary>True for the reasons that keep a file out of the catalogue</summary>
    public static bool OutOfCatalogue(string reason) => reason is TextBook or IgnoredByAdmin;

    /// <summary>
    /// True for the reasons the server decided by itself when it read the file, so reading it again (with today's rules) can change
    /// them: needs a look, text book, unreadable, damaged pages, encrypted, unsupported. An admin's decision (ignored, included) stays.
    /// </summary>
    public static bool CanCheckAgain(string reason) => reason is NeedsALook or TextBook or Unreadable or DamagedPages or Encrypted or Unsupported;

    /// <summary>
    /// <see cref="Describe(string?)"/> followed by what exactly went wrong (<c>media.comment_detail</c>: the exception, the pages
    /// that failed and why), so an admin sees more than "unknown error"
    /// </summary>
    public static string? Describe(string? comment, string? detail)
    {
        var text = Describe(comment);
        if (string.IsNullOrWhiteSpace(detail))
        {
            return text;
        }
        // older details start with the comment code itself ("ERR_1007 [a.jpg, b.jpg]")
        var specific = detail.Length > 9 && detail.StartsWith("ERR_", StringComparison.Ordinal) && detail[8] == ' ' ? detail[9..] : detail;
        return text is null ? specific : $"{text}: {specific}";
    }

    /// <summary>A readable text for Komga's media comment codes (<c>ERR_1002</c> ...); null for an empty comment</summary>
    public static string? Describe(string? comment)
    {
        if (string.IsNullOrWhiteSpace(comment))
        {
            return null;
        }
        var code = comment.Length >= 8 ? comment[..8] : comment;
        return code switch
        {
            "ERR_1000" => "The file could not be read (access denied)",
            "ERR_1001" => "The file type is not supported",
            "ERR_1002" => "The file is encrypted",
            "ERR_1004" => "Multi-volume archives are not supported",
            "ERR_1005" => "Unknown error while analyzing the file",
            "ERR_1006" => "The file contains no pages",
            "ERR_1007" => "Some pages could not be read",
            "ERR_1008" => "The archive is damaged or exceeds the limits",
            "ERR_1018" => "The file was not found",
            "ERR_1032" => "The EPUB has a wrong media type",
            _ => comment.Length > 200 ? comment[..200] : comment,
        };
    }
}

/// <summary>
/// One page the analysis looked at to decide whether a PDF is a comic or a text book (<c>media.content_samples</c>), so an admin
/// sees why a file needs a look. A page counts as a comic page when pictures cover at least 85 % of it (or one picture fills its
/// height or width and half of it) and it has at most 40 visible letters or only short lines of text (lettering); as a text page with at least 200 visible letters;
/// otherwise it is unclear. The book is a comic when at least 80 % of the pages are comic pages, a text book when at most 20 % are
/// and at least half are text pages (docs/architecture.md, "PDF and EPUB").
/// </summary>
/// <param name="Page">The page number (from 1)</param>
/// <param name="Kind">COMIC, TEXT or UNKNOWN: what the page looked like</param>
/// <param name="Pictures">How much of the page pictures cover, in percent (0 to 100)</param>
/// <param name="Fitted">True when one picture fills the page's height or width (a scan fitted to a page of another shape)</param>
/// <param name="Letters">The visible letters on the page (an invisible OCR layer does not count)</param>
/// <param name="WideLines">
/// Visible text lines across 40 % of the page's width or more: running text. A page covered by pictures with at most two of them is
/// a comic page however much text it has (the lettering of a digital comic: balloons and captions in short lines)
/// </param>
public sealed record ContentSample(int Page, string Kind, int Pictures, bool Fitted, int Letters, int WideLines = 0);

/// <summary>A file on the ignored files list</summary>
/// <param name="Id">The book id of the file (use it with <c>ignored/{id}/include</c> and <c>/api/v1/books/{id}/file</c>)</param>
/// <param name="Path">The path relative to the library root</param>
/// <param name="Format">PDF, EPUB, CBZ, CBR, CB7, CBT or the extension</param>
/// <param name="Reason">One of <see cref="IgnoredReasons"/></param>
/// <param name="Detail">A readable explanation (the analysis comment), or null</param>
/// <param name="ContentKind">COMIC, TEXT, UNKNOWN for PDFs and EPUBs, null otherwise</param>
/// <param name="Override">The admin's decision for this file: INCLUDE, IGNORE, or null (automatic)</param>
/// <param name="FirstSeen">When the scanner first found the file</param>
/// <param name="LastSeen">When a scan last saw it</param>
/// <param name="InCatalogue">True when the file is still a book of the catalogue (listed only: needs a look, failed, included)</param>
/// <param name="LastRead">When the file was last read (analyzed); the time of the last "Check again" that ran</param>
/// <param name="Check">The state of a requested re-read: one of <see cref="IgnoredFileChecks"/> (QUEUED, RUNNING, PAUSED), or null when none waits or runs</param>
/// <param name="PagesCount">The number of pages the server read from the file (0 when it has none, such as a text EPUB or an unreadable file)</param>
/// <param name="ThumbnailId">The id of the book's cover thumbnail (version it with <c>?v=</c>), or null when it has none yet</param>
/// <param name="Samples">
/// For PDFs: the pages the analysis looked at to tell a comic from a text book, and what each looked like; null for other files
/// and for PDFs read before the server kept them ("Check again" fills them)
/// </param>
public sealed record IgnoredFile(
    string Id,
    string LibraryId,
    string LibraryName,
    string Path,
    string Name,
    long Size,
    string Format,
    string MediaStatus,
    string Reason,
    string? Detail,
    string? ContentKind,
    string? Override,
    DateTime FirstSeen,
    DateTime LastSeen,
    bool InCatalogue,
    DateTime LastRead,
    string? Check,
    int PagesCount,
    string? ThumbnailId,
    IReadOnlyList<ContentSample>? Samples = null);

/// <summary>The states of a requested re-read of a file on the ignored files list (<c>check</c>)</summary>
public static class IgnoredFileChecks
{
    /// <summary>Waits in the task queue behind other work</summary>
    public const string Queued = "QUEUED";

    /// <summary>The file is being read now</summary>
    public const string Running = "RUNNING";

    /// <summary>Waits in the task queue while an admin paused the background work</summary>
    public const string Paused = "PAUSED";
}

/// <summary>Counts for the admin navigation (<c>GET /api/stripwolf/v1/ignored/summary</c>)</summary>
/// <param name="Ignored">Files kept out of the catalogue</param>
/// <param name="NeedsALook">Unclassified PDFs/EPUBs nobody decided about yet</param>
/// <param name="Failed">Unreadable, damaged, encrypted and unsupported files nobody decided about yet</param>
/// <param name="Reasons">Number of files per reason (every reason, 0 included)</param>
public sealed record IgnoredSummary(int Ignored, int NeedsALook, int Failed, IReadOnlyDictionary<string, int> Reasons);

/// <summary>What a "Check again" of files on the ignored files list queued (<c>POST /api/stripwolf/v1/admin/ignored/check-again</c>)</summary>
/// <param name="Queued">Files queued to be read again (a file whose re-read already waits or runs counts too)</param>
/// <param name="Reconverting">PDFs of those whose CBZ in the library's write folder will be made again after the re-read, with today's rules</param>
public sealed record IgnoredCheckAgain(int Queued, int Reconverting);
