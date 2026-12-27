

namespace StripWolf.Server.Application.Persistence;

/// <summary>A PDF, EPUB or solid archive of a library that has no current CBZ yet (see <see cref="IConversionRepository.ListCandidatesAsync"/>)</summary>
/// <param name="Stamp">The source file's state (size:modification time) the conversion is recorded with</param>
/// <param name="Solid">True for a solid RAR or 7z archive</param>
public sealed record ConversionCandidate(string BookId, string SeriesId, string Url, string MediaType, string? ContentKind, string Stamp, bool Solid = false);


/// <summary>A PDF, EPUB or solid archive of a library that the server converts (see <see cref="IConversionRepository.ListConvertibleAsync"/>)</summary>
/// <param name="LibraryCbz">A live CBZ made from its current file state exists (a library conversion)</param>
public sealed record ConvertibleBook(string BookId, long FileSize, DateTime FileLastModified, string MediaType, string? ContentKind, bool Solid, bool LibraryCbz);


/// <summary>A book of a library with a stored CBZ (see <see cref="IConversionRepository.ListStoredAsync"/>)</summary>
/// <param name="Url">The book's own file, the original</param>
/// <param name="Smaller">The CBZ is a smaller copy an admin asked for</param>
public sealed record StoredBookFile(string BookId, string Url, string File, string? Stamp, bool Smaller = false);

/// <summary>The CBZ a library conversion stored for a book (<c>book.converted_file</c>) and the file state it was made from</summary>
/// <param name="BookId">The book, where a list of them needs it</param>
/// <param name="Smaller">The CBZ is a smaller copy an admin asked for</param>
public sealed record StoredConversion(string File, string? Stamp, string BookId = "", bool Smaller = false);

/// <summary>A stored CBZ that takes its original's place when that is gone (see <see cref="IConversionRepository.ListReplacingAsync"/>)</summary>
/// <param name="Url">The book's own file, the original</param>
/// <param name="File">The stored CBZ</param>
/// <param name="Current">The CBZ was made from the original as the last scan saw it</param>
/// <param name="Deleted">The book is in the trash (its original is gone)</param>
/// <param name="Smaller">The CBZ is a smaller copy an admin asked for</param>
public sealed record ReplacingCopy(string BookId, string Url, string File, bool Current, bool Deleted, bool Smaller);

/// <summary>A book whose original its stored CBZ could replace (see <see cref="IConversionRepository.ListReplaceableAsync"/>)</summary>
/// <param name="Url">The original</param>
/// <param name="ConvertedBytes">The size of the CBZ, 0 when it is not known yet</param>
/// <param name="Smaller">The CBZ is a smaller copy an admin asked for</param>
public sealed record ReplaceableOriginal(string BookId, string Url, long OriginalBytes, long ConvertedBytes, bool Smaller);
