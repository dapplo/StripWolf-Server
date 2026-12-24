namespace StripWolf.Server.Contracts.Admin;

/// <summary><c>GET /api/stripwolf/v1/admin/missing-books?library_id=</c> (docs/missing-books.md): the series with gaps in their numbers</summary>
/// <param name="Series">By title; those marked complete too</param>
/// <param name="Remotes">The remote servers that are looked at for the missing books</param>
/// <param name="ToCheck">How many of the series still wait for their look-up on the remote servers</param>
public sealed record MissingBooksDto(List<MissingSeriesDto> Series, List<MissingRemoteDto> Remotes, int ToCheck);

/// <summary>
/// A remote server; <paramref name="Problem"/>: why it did not answer the last time, null when it did; <paramref name="CheckedDate"/>: in the answer for
/// one series, when it was looked up there, null: not yet
/// </summary>
public sealed record MissingRemoteDto(string Id, string Name, string? Problem, DateTime? CheckedDate = null);

/// <summary>A series with missing numbers</summary>
/// <param name="Books">How many books it has here</param>
/// <param name="First">Where its numbers begin: 1, or its first number when only a later part of the series is here</param>
/// <param name="Last">Its highest number</param>
/// <param name="Missing">The numbers in between that no book has, without the ignored ones; empty when complete</param>
/// <param name="Ignored">Numbers an admin said are not missing</param>
/// <param name="Complete">An admin marked the series complete</param>
/// <param name="Found">The missing books, and newer ones than <paramref name="Last"/>, that remote servers have: by number, the best copy of a number first</param>
/// <param name="CheckedDate">When it was looked up on the remote servers, null: not on all of them yet</param>
/// <param name="Error">Why a look-up failed</param>
/// <param name="Checking">A look-up asked for with <c>POST .../check</c> waits or runs</param>
public sealed record MissingSeriesDto(string SeriesId, string LibraryId, string Title, int Books, int First, int Last, List<int> Missing, List<int> Ignored, bool Complete,
    List<MissingFoundDto> Found, DateTime? CheckedDate, string? Error, bool Checking);

/// <summary>A missing book on a remote server</summary>
/// <param name="RemoteId">The remote server</param>
/// <param name="BookId">The book on the remote</param>
/// <param name="Number">Its number</param>
/// <param name="Title">Its title on the remote, "" when unknown</param>
/// <param name="FileName">Its file name</param>
/// <param name="Size">Its size in bytes</param>
/// <param name="ImportState">QUEUED, DOWNLOADING, DOWNLOADED (it is in the import folder) or FAILED once it was retrieved, else null</param>
/// <param name="ImportError">Why that failed</param>
/// <param name="RemoteLibrary">The name of its library on the remote server, "" while unknown</param>
public sealed record MissingFoundDto(string RemoteId, string BookId, int Number, string Title, string FileName, long Size, string? ImportState, string? ImportError,
    string RemoteLibrary = "");

/// <summary><c>GET missing-books/{seriesId}</c>: what is known to be missing of one series, for its page; nothing is asked for it</summary>
/// <param name="Complete">An admin marked the series complete</param>
/// <param name="Ignored">Numbers an admin said are not missing</param>
/// <param name="Numbers">Its gaps and what remote servers have; null when its numbers do not run on, such as a reading order</param>
/// <param name="Catalogue">What the catalogue volume it is matched to has more; null when it is not matched</param>
/// <param name="Remotes">The remote servers that are looked at</param>
public sealed record SeriesMissingDto(bool Complete, List<int> Ignored, MissingSeriesDto? Numbers, CatalogueMissingDto? Catalogue, List<MissingRemoteDto> Remotes);

/// <summary>The issues of the catalogue volume a series is matched to ("Find in catalogue") that the series lacks</summary>
/// <param name="Catalogue"><c>METRON</c> or <c>GCD</c> (Grand Comics Database, CC BY-SA 4.0: name it where its data is shown)</param>
/// <param name="CheckedDate">When the catalogue was asked for the issues, null: not yet</param>
/// <param name="IssueCount">How many issues the volume has</param>
/// <param name="Missing">The issues no book is, without the ignored numbers; empty when the series is marked complete</param>
/// <param name="Announced">Such issues whose cover date is still to come</param>
/// <param name="Automatic">The server found the volume by the series' name; no admin has confirmed it</param>
/// <param name="Url">The volume's page in the catalogue, or null</param>
public sealed record CatalogueMissingDto(string Catalogue, string VolumeId, string VolumeName, int? YearBegan, DateTime? CheckedDate, int IssueCount,
    List<CatalogueMissingIssueDto> Missing, List<CatalogueMissingIssueDto> Announced, bool Automatic = false, string? Url = null);

public sealed record CatalogueMissingIssueDto(string Number, DateOnly? CoverDate);

/// <summary>Body of <c>PUT missing-books/{seriesId}</c>: what an admin decided about the series</summary>
public sealed record MissingChoiceDto(bool Complete, List<int>? Ignored);

/// <summary>Body of <c>POST missing-books/{seriesId}/retrieve</c>: the books to download into the library's import folder</summary>
public sealed record MissingRetrieveDto(List<MissingPickDto> Books);

public sealed record MissingPickDto(string RemoteId, string BookId);
