namespace StripWolf.Server.Contracts.Admin;

/// <summary>
/// The loose books of a library (<c>GET /api/stripwolf/v1/admin/loose-books?library_id=</c>, docs/loose-books.md): books in the
/// library's root or one-shots folder, which the scanner makes one-shots, with the series each may join
/// </summary>
/// <param name="Sure">How many of them <c>POST loose-books/join-sure</c> would join</param>
public sealed record LooseBooksDto(List<LooseBookDto> Books, int Sure);

/// <summary>A loose book and the series it may join</summary>
/// <param name="SeriesId">Its one-shot series</param>
/// <param name="Path">Its file, relative to the library folder</param>
/// <param name="SuggestedSeriesId">The series of the library it may join, null when none fits</param>
/// <param name="SuggestedSeriesTitle">That series' title, or the name of a series the library does not have (no join possible)</param>
/// <param name="Number">Its number, as ComicInfo or the file name gives it</param>
/// <param name="Sure">The server is sure: one existing series, its number is free there, and no book of a series is the same book</param>
/// <param name="Reason">Why it is not sure: NO_SERIES, SEVERAL_SERIES, ONE_SOURCE (a series the library does not have), NO_NUMBER,
/// NUMBER_TAKEN (the series has this number), SAME_FILE / SAME_ISBN (<see cref="Twin"/> is the same book); null when sure</param>
/// <param name="Sources">Where the series name came from: COMICINFO, FILE_NAME</param>
/// <param name="Twin">A book of a series that is the same book (same file hash or ISBN): a duplicate, see the Duplicates page</param>
public sealed record LooseBookDto(string BookId, string SeriesId, string Name, string Path, string? SuggestedSeriesId, string? SuggestedSeriesTitle,
    string? Number, bool Sure, string? Reason, List<string> Sources, LooseBookTwinDto? Twin);

/// <summary>The book of a series that is the same book as a loose book</summary>
/// <param name="Reason">SAME_FILE or SAME_ISBN</param>
public sealed record LooseBookTwinDto(string BookId, string Name, string SeriesId, string SeriesTitle, string Reason);

/// <summary>A series of the library a loose book can join (<c>GET loose-books/series</c>)</summary>
public sealed record LooseBookSeriesDto(string Id, string Title);

/// <summary>Body of <c>POST loose-books/join</c>: the books to join, each to a series</summary>
public sealed record LooseBookJoinRequestDto(List<LooseBookJoinItemDto> Joins);

public sealed record LooseBookJoinItemDto(string BookId, string SeriesId);

/// <summary>What a join did: books joined, and books skipped (not loose any more, file or series gone)</summary>
public sealed record LooseBookJoinResultDto(int Joined, int Skipped);

/// <summary>A loose book an admin joined to a series (<c>GET loose-books/joins</c>); undone with <c>DELETE loose-books/joins?path=</c></summary>
/// <param name="Path">The book file, as the server knows it (pass it to the undo)</param>
/// <param name="RelativePath">The book file relative to the library folder</param>
/// <param name="BookId">Its book, null when the file is gone</param>
/// <param name="SeriesId">Its series, null when the series folder is gone (the book is a one-shot again then)</param>
public sealed record LooseBookJoinDto(string Path, string RelativePath, string? BookId, string? BookName, string? SeriesId, string? SeriesTitle, DateTime JoinedDate);
