namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>KnownIdentificationRepository</c> (docs/identification-file.md)</summary>
public interface IKnownIdentificationRepository
{
    /// <summary>
    /// What this server's own searches found, one entry per book file (by hash) after <paramref name="afterHash"/> (null: from the
    /// start), in hash order, from at most <paramref name="limit"/> books: the barcode search and the OCR of a book at the file state
    /// it has now, without failed ones. Copies of a file are one entry, so fewer than asked for does not mean the end; an empty list
    /// does. Books without a file hash are left out.
    /// </summary>
    Task<List<KnownIdentification>> ListOwnAsync(string? afterHash, int limit, CancellationToken cancellationToken = default);

    /// <summary>
    /// The catalogue answers this server keeps (<c>isbn_lookup</c>), without failed ones, after <paramref name="after"/> (null: from the
    /// start) in code and source order, at most <paramref name="limit"/>
    /// </summary>
    Task<List<KnownLookup>> ListLookupsAsync((string Code, string Source)? after, int limit, CancellationToken cancellationToken = default);

    /// <summary>Stores records of an identification file, replacing older ones of the same hash</summary>
    Task StoreAsync(IReadOnlyList<KnownRecord> records, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores catalogue answers of an identification file in the server's cache (<c>isbn_lookup</c>) where it has none for the code
    /// and source, only a failed one, or an older one; the number stored
    /// </summary>
    Task<int> StoreLookupsAsync(IReadOnlyList<KnownLookup> lookups, CancellationToken cancellationToken = default);

    /// <summary>
    /// The books of a library after <paramref name="afterBookId"/> (in id order, at most <paramref name="limit"/>) whose file hash has a
    /// stored record with a result the book has none of its own for at the file state it has now: a barcode result for a book the
    /// barcode search would read, an OCR result for a book without an ISBN of its own (whether the library's searches are on or not)
    /// </summary>
    Task<List<KnownMatch>> ListMatchesAsync(string libraryId, string? afterBookId, int limit, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores the results as if the book's searches had found them (in one transaction; a book whose file changed meanwhile is left
    /// alone); the number of books that got an ISBN
    /// </summary>
    Task<int> ApplyAsync(IReadOnlyList<KnownApply> results, CancellationToken cancellationToken = default);

    /// <summary>The stored records and how many books of the catalogue have a file one is for</summary>
    Task<KnownIdentificationCounts> CountAsync(CancellationToken cancellationToken = default);

    /// <summary>Removes every stored record (the catalogue answers stay in the cache)</summary>
    Task ClearAsync(CancellationToken cancellationToken = default);

    /// <summary>Removes the stored record of the book's file, so a search the book is read again by is not undone by it</summary>
    Task ForgetAsync(string bookId, CancellationToken cancellationToken = default);
}

/// <summary>A barcode search result as kept for a file (<c>book_barcode</c> without the file state)</summary>
/// <param name="ReaderVersion">The barcode reader version that searched</param>
/// <param name="Result">One of <see cref="BarcodeResults"/> (never FAILED)</param>
/// <param name="Code">With FOUND: the code as stored, "&lt;EAN-13&gt;" or "&lt;EAN-13&gt; &lt;add-on&gt;"</param>
/// <param name="Page">The 1-based page the code was on (FOUND) or the last page searched</param>
public sealed record KnownBarcode(int ReaderVersion, string Result, string? Code, int Page);

/// <summary>An OCR search result as kept for a file (<c>book_ocr</c> without the file state, its ISBNs and kept pages)</summary>
/// <param name="ReaderVersion">The <c>ImprintPages.Version</c> that searched</param>
/// <param name="Scan">The result as the OCR stores it, with <see cref="OcrScan.PageTexts"/> the pages kept</param>
public sealed record KnownOcr(int ReaderVersion, OcrScan Scan);

/// <summary>What the searches found in one book file</summary>
/// <param name="FileHash">The XXH3-128 of the file (<c>book.file_hash</c>, 32 lower-case hex digits)</param>
public sealed record KnownIdentification(string FileHash, KnownBarcode? Barcode, KnownOcr? Ocr);

/// <summary>A catalogue answer (<c>isbn_lookup</c>): by ISBN (or UPC) and catalogue</summary>
/// <param name="Result">FOUND or NONE (failed answers are not kept)</param>
/// <param name="Record">With FOUND: the normalized record as JSON</param>
public sealed record KnownLookup(string Code, string Source, string Result, string? Record, DateTime LookedUp);

/// <summary>A record as stored (<c>known_identification</c>): <paramref name="Record"/> is the packed record, opaque to the store</summary>
public sealed record KnownRecord(string FileHash, bool HasBarcode, bool HasOcr, byte[] Record);

/// <summary>A book with a stored record to take over (<see cref="IKnownIdentificationRepository.ListMatchesAsync"/>)</summary>
/// <param name="Barcode">The book takes over the barcode result</param>
/// <param name="Ocr">The book takes over the OCR result</param>
public sealed record KnownMatch(string BookId, long FileSize, DateTime FileLastModified, byte[] Record, bool Barcode, bool Ocr);

/// <summary>The results a book takes over, stored for its file state <paramref name="FileSize"/>/<paramref name="FileLastModified"/></summary>
/// <param name="BarcodeIsbn">The ISBN of <paramref name="Barcode"/>'s code, null when it is none</param>
public sealed record KnownApply(string BookId, long FileSize, DateTime FileLastModified, KnownBarcode? Barcode, string? BarcodeIsbn, KnownOcr? Ocr);

/// <summary>What the identification records hold (<see cref="IKnownIdentificationRepository.CountAsync"/>)</summary>
/// <param name="Files">Stored records (book files)</param>
/// <param name="WithBarcode">Of those, records with a barcode result</param>
/// <param name="WithOcr">Of those, records with an OCR result</param>
/// <param name="MatchingBooks">Books of the catalogue whose file has a record</param>
/// <param name="LastImport">When records were last stored, null without records</param>
public sealed record KnownIdentificationCounts(int Files, int WithBarcode, int WithOcr, int MatchingBooks, DateTime? LastImport);
