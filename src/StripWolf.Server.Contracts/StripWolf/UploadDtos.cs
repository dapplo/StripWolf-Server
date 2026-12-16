using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Contracts.StripWolf;

/// <summary>
/// Body of <c>POST /api/stripwolf/v1/uploads</c>: starts a resumable upload session (see docs/stripwolf-api.md, "Uploads").
/// </summary>
/// <remarks>
/// <see cref="Series"/> and <see cref="FileName"/> are untrusted: the server keeps only a sanitized final path component of each.
/// The stored extension comes from the detected content, never from <see cref="FileName"/>.
/// </remarks>
public sealed record UploadCreateDto
{
    /// <summary>The writable library to store the book in (may be omitted for a replacement of a book of a writable library: then its library)</summary>
    public string? LibraryId { get; init; }

    /// <summary>
    /// Series folder name, for <see cref="Placement"/> <c>SERIES</c> (and a replacement); empty with <c>AUTO</c> and <c>ONESHOT</c>
    /// </summary>
    public string? Series { get; init; }

    /// <summary>The client's file name (its extension is ignored)</summary>
    public string FileName { get; init; } = "";

    /// <summary>The exact size of the whole file in bytes (required)</summary>
    public long? Size { get; init; }

    /// <summary>Optional XXH128 of the whole file as 32 lowercase hex characters; checked on completion</summary>
    public string? Xxh128 { get; init; }

    /// <summary>Optional: the book this upload replaces. The upload becomes a new book and that book is hidden; no file is overwritten or deleted.</summary>
    public string? ReplacesBookId { get; init; }

    /// <summary>
    /// Where the book goes (<see cref="UploadPlacements"/>): <c>AUTO</c> (identified like a file of an import folder: into the series it
    /// belongs to, else the one-shots folder), <c>SERIES</c> (into <see cref="Series"/>) or <c>ONESHOT</c>. Null: <c>SERIES</c> when
    /// <see cref="Series"/> is given, else <c>AUTO</c>. Ignored for a replacement, which goes where its original's series is.
    /// </summary>
    public string? Placement { get; init; }
}

/// <summary>Values of <see cref="UploadCreateDto.Placement"/></summary>
public static class UploadPlacements
{
    /// <summary>Identified like a file of an import folder: into the series it belongs to, else the one-shots folder</summary>
    public const string Auto = "AUTO";

    /// <summary>Into the series the client names</summary>
    public const string Series = "SERIES";

    /// <summary>A one-shot: into the library's one-shots folder (a folder of its own when the library has none)</summary>
    public const string Oneshot = "ONESHOT";

    public static readonly IReadOnlyList<string> All = [Auto, Series, Oneshot];
}

/// <summary>State of an upload session (<c>POST</c>, <c>GET</c> and <c>DELETE /api/stripwolf/v1/uploads/{id}</c>)</summary>
public sealed record UploadSessionDto
{
    public string Id { get; init; } = "";
    public string LibraryId { get; init; } = "";

    /// <summary>The sanitized series folder name (null for a one-shot)</summary>
    public string? Series { get; init; }

    /// <summary>The sanitized file name without extension</summary>
    public string FileName { get; init; } = "";
    public long Size { get; init; }

    /// <summary>Bytes received so far: the offset of the next chunk</summary>
    public long Offset { get; init; }

    /// <summary>The preferred chunk size; also the largest chunk the server accepts in one request</summary>
    public int ChunkSize { get; init; }

    /// <summary>When the session expires if nothing more is received</summary>
    public DateTime Expires { get; init; }
    public string? ReplacesBookId { get; init; }

    /// <summary>Where the book goes (<see cref="UploadPlacements"/>), as resolved when the session started</summary>
    public string Placement { get; init; } = UploadPlacements.Auto;

    /// <summary>
    /// <c>UPLOADING</c> while bytes are expected, <c>CHECKING</c> after <c>POST uploads/{id}/complete?background=true</c> while the
    /// server converts, identifies and stores the file, then <c>STORED</c> (<see cref="BookId"/>) or <c>FAILED</c> (<see cref="Error"/>)
    /// </summary>
    public string State { get; init; } = UploadStates.Uploading;

    /// <summary>The stored book (state <c>STORED</c>)</summary>
    public string? BookId { get; init; }

    /// <summary>Why the file was not stored (state <c>FAILED</c>)</summary>
    public string? Error { get; init; }
}

/// <summary>Values of the upload session's <c>State</c></summary>
public static class UploadStates
{
    public const string Uploading = "UPLOADING";
    public const string Checking = "CHECKING";
    public const string Stored = "STORED";
    public const string Failed = "FAILED";
}

/// <summary>Upload capabilities of the caller (part of <see cref="CapabilitiesDto"/>)</summary>
/// <param name="LibraryIds">The writable libraries the caller may upload to (empty without the UPLOAD role)</param>
/// <param name="MaxFileBytes">Largest accepted file</param>
/// <param name="ChunkBytes">Preferred and largest chunk of <c>PATCH uploads/{id}</c></param>
/// <param name="MaxSessionsPerUser">Open sessions per user</param>
public sealed record UploadCapabilitiesDto(IReadOnlyList<string> LibraryIds, long MaxFileBytes, int ChunkBytes, int MaxSessionsPerUser);

/// <summary>
/// <c>GET /api/stripwolf/v1/books/{id}/file</c>: where a book's file lives and what the caller may do with it.
/// </summary>
public sealed record BookFileStateDto
{
    public string BookId { get; init; } = "";
    public string LibraryId { get; init; } = "";

    /// <summary>The server may change the book's file: it lies in its library's write folder (or the root of a writable library)</summary>
    public bool Writable { get; init; }

    /// <summary>The caller may upload a file that replaces this book (a new book; this one is then hidden, its file never changed)</summary>
    public bool CanReplace { get; init; }

    /// <summary>The caller may delete the file (<see cref="Writable"/>, own upload or admin)</summary>
    public bool CanDelete { get; init; }

    /// <summary>Id of the user who uploaded the file (null for files found by the scanner or when that user is gone)</summary>
    public string? UploadedBy { get; init; }
    public DateTime? UploadedDate { get; init; }

    /// <summary>The book this book replaces (hidden while this one exists), when the caller can see it</summary>
    public string? Supersedes { get; init; }

    /// <summary>The live replacement of this book, when the caller can see it (this book is then hidden from lists)</summary>
    public string? SupersededBy { get; init; }

    /// <summary>
    /// The server stored a CBZ made from this book's current file in its library's write folder (library option <c>convertToCbz</c>):
    /// pages are read from it and it is the default download of <c>GET books/{id}/file</c> (<c>?rendition=original</c> sends the original)
    /// </summary>
    public bool Converted { get; init; }
}

/// <summary><c>GET /api/stripwolf/v1/libraries/{id}/folders</c>: the existing series folder names of a library that takes uploads</summary>
public sealed record LibraryFoldersDto(string LibraryId, IReadOnlyList<string> Folders);

/// <summary>
/// Body of <c>POST /api/stripwolf/v1/uploads/check</c>: what a client knows about a file before it uploads it. Every field is optional;
/// values that are not valid are ignored.
/// </summary>
public sealed record UploadCheckDto
{
    /// <summary>XXH128 of the whole file as 32 hex characters (as <see cref="UploadCreateDto.Xxh128"/>)</summary>
    public string? Xxh128 { get; init; }

    /// <summary>The book's ISBN (ISBN-10 or ISBN-13, hyphens and spaces allowed), e.g. from its ComicInfo.xml <c>GTIN</c></summary>
    public string? Isbn { get; init; }

    /// <summary>Another barcode number of the book (EAN-13, UPC-A, EAN-8, with or without an add-on); an ISBN here counts as <see cref="Isbn"/></summary>
    public string? Gtin { get; init; }
}

/// <summary>Answer of <c>POST /api/stripwolf/v1/uploads/check</c>: the books the caller sees that the upload would duplicate</summary>
/// <param name="Duplicates">Each book once, identical files first; empty when the upload duplicates nothing the caller sees</param>
public sealed record UploadCheckResultDto(IReadOnlyList<UploadDuplicateDto> Duplicates);

/// <summary>A book an upload would duplicate</summary>
/// <param name="Reasons">Why: <c>FILE</c> (the same file), <c>ISBN</c>, <c>GTIN</c> (<see cref="UploadDuplicateReasons"/>)</param>
/// <param name="Book">The book, as <c>GET books/{id}</c> answers it</param>
public sealed record UploadDuplicateDto(IReadOnlyList<string> Reasons, BookDto Book);

/// <summary>Values of <see cref="UploadDuplicateDto.Reasons"/></summary>
public static class UploadDuplicateReasons
{
    /// <summary>The identical file (the same XXH128); only books whose library hashes files (<c>hashFiles</c>) and that were hashed already</summary>
    public const string File = "FILE";

    /// <summary>The same ISBN-13</summary>
    public const string Isbn = "ISBN";

    /// <summary>The same barcode number that is not an ISBN</summary>
    public const string Gtin = "GTIN";
}
