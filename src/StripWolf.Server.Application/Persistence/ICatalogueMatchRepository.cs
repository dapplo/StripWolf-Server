namespace StripWolf.Server.Application.Persistence;

/// <summary>The states of a book's catalogue match (<c>book_catalogue_match.state</c>, docs/isbn-lookup.md "Find in catalogue")</summary>
public static class CatalogueMatchStates
{
    /// <summary>Matched; the issue's details are still to be fetched and filled in</summary>
    public const string Pending = "PENDING";

    /// <summary>The issue's details were filled in (what was empty)</summary>
    public const string Applied = "APPLIED";

    /// <summary>The catalogue could not be asked: tried again later</summary>
    public const string Failed = "FAILED";

    /// <summary>The volume had no issue with the book's number when it was checked</summary>
    public const string None = "NONE";

    /// <summary>An admin left the book unticked: never matched by itself</summary>
    public const string Skipped = "SKIPPED";
}

/// <summary>The volume a series is matched to</summary>
/// <param name="ListOnly">The server found the volume by itself: only its issue list is used, to name what is missing; its books are not
/// matched to the issues, until an admin applies a match</param>
public sealed record SeriesCatalogueMatch(string SeriesId, string Source, string VolumeId, string VolumeName, int? YearBegan, DateTime MatchedDate, bool ListOnly = false);

/// <summary>What a background search for a series' volume came to (<c>series_volume_search.result</c>, docs/missing-books.md)</summary>
public static class VolumeSearchResults
{
    /// <summary>A volume was found (<see cref="SeriesCatalogueMatch.ListOnly"/>)</summary>
    public const string Found = "FOUND";

    /// <summary>No sure volume: searched again after a while or when the title changes</summary>
    public const string None = "NONE";

    /// <summary>The catalogue could not be asked: tried again later</summary>
    public const string Failed = "FAILED";

    /// <summary>An admin forgot the series' volume: never searched by itself again</summary>
    public const string Dismissed = "DISMISSED";
}

/// <summary>A series whose volume is to be searched for</summary>
/// <param name="Language">Its own language, empty when it has none</param>
public sealed record VolumeSearchSeries(string SeriesId, string Title, string Folder, string Language);

/// <summary>A book's match to an issue of its series' volume</summary>
/// <param name="IssueId">The issue, empty for <see cref="CatalogueMatchStates.None"/> and <see cref="CatalogueMatchStates.Skipped"/></param>
/// <param name="Number">The book's number when it was matched</param>
/// <param name="Fields">What the details filled (<see cref="CatalogueMatchStates.Applied"/>)</param>
/// <param name="ByPerson">An admin ticked it (else it was matched by number when the book came)</param>
public sealed record BookCatalogueMatch(string BookId, string Source, string VolumeId, string IssueId, string Number, string State, IReadOnlyList<string> Fields,
    bool ByPerson, DateTime CheckedDate);

/// <summary>A match whose issue's details are to be fetched and filled in</summary>
/// <param name="Record">The details fetched before (JSON of a <c>BookRecord</c>), or null</param>
public sealed record PendingCatalogueMatch(string BookId, string SeriesId, string Source, string IssueId, string? Record);

/// <summary>The issues of a series' volume, as the catalogue listed them</summary>
/// <param name="CheckedDate">When the catalogue was asked</param>
/// <param name="Issues">In the catalogue's order; without cover images</param>
public sealed record SeriesIssueList(DateTime CheckedDate, IReadOnlyList<CatalogueIssue> Issues);

/// <summary>Port: series matched to catalogue volumes and their books' issues (docs/isbn-lookup.md, "Find in catalogue")</summary>
public interface ICatalogueMatchRepository
{
    /// <summary>The series' volume, or null when it is not matched</summary>
    Task<SeriesCatalogueMatch?> GetSeriesAsync(string seriesId, CancellationToken cancellationToken = default);

    /// <summary>The matches of the series' books, by book</summary>
    Task<Dictionary<string, BookCatalogueMatch>> BooksAsync(string seriesId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Matches the series to <paramref name="volume"/> and its books as given (each to an issue, or <see cref="CatalogueMatchStates.Skipped"/>
    /// without one), as an admin's choice. A book that keeps its issue keeps its state (its details are not fetched again); one with
    /// another issue becomes <see cref="CatalogueMatchStates.Pending"/>. Books of another series are left out. Returns how many books
    /// are pending.
    /// </summary>
    Task<int> SaveAsync(SeriesCatalogueMatch volume, IReadOnlyList<(string BookId, string Number, string? IssueId)> books, string? userId,
        CancellationToken cancellationToken = default);

    /// <summary>Forgets the series' volume and its books' matches (what was filled stays), and never searches one by itself again; false when it had none</summary>
    Task<bool> ForgetAsync(string seriesId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The library's matches whose details are to be fetched, of one series or of every series: pending ones, and failed ones
    /// checked before <paramref name="retryFailedBefore"/>; books not deleted, at most <paramref name="max"/>, of the catalogues
    /// <paramref name="sources"/>
    /// </summary>
    Task<List<PendingCatalogueMatch>> ListPendingAsync(string libraryId, string? seriesId, IReadOnlyCollection<string> sources, DateTime retryFailedBefore, int max, CancellationToken cancellationToken = default);

    /// <summary>
    /// The library's matched series with books to line up by themselves: books with a number and no match yet, or a
    /// <see cref="CatalogueMatchStates.None"/> checked before <paramref name="retryNoneBefore"/> or for another number; with those books
    /// </summary>
    Task<List<(SeriesCatalogueMatch Volume, List<(string BookId, string Number)> Books)>> ListNewBooksAsync(string libraryId, IReadOnlyCollection<string> sources, DateTime retryNoneBefore,
        CancellationToken cancellationToken = default);

    /// <summary>The stored issues of the volume the series is matched to, or null when it is not matched or they were not fetched yet</summary>
    Task<SeriesIssueList?> IssueListAsync(string seriesId, CancellationToken cancellationToken = default);

    /// <summary>Stores the issues of a series' volume in place of the earlier ones; nothing when the series is matched to another volume meanwhile</summary>
    Task SaveIssueListAsync(SeriesCatalogueMatch volume, IReadOnlyList<CatalogueIssue> issues, CancellationToken cancellationToken = default);

    /// <summary>
    /// The library's matched series (or the one given) of <paramref name="sources"/> whose issues were never stored or before
    /// <paramref name="checkedBefore"/> (<paramref name="listOnlyBefore"/> for a volume the server found by itself), the oldest first
    /// </summary>
    Task<List<SeriesCatalogueMatch>> ListDueIssueListsAsync(string libraryId, string? seriesId, IReadOnlyCollection<string> sources, DateTime checkedBefore, DateTime listOnlyBefore, CancellationToken cancellationToken = default);

    /// <summary>Whether <see cref="ListPendingAsync"/>, <see cref="ListNewBooksAsync"/> or <see cref="ListDueIssueListsAsync"/> would find anything</summary>
    Task<bool> HasWorkAsync(string libraryId, IReadOnlyCollection<string> sources, DateTime retryFailedBefore, DateTime retryNoneBefore, DateTime listsCheckedBefore,
        DateTime listOnlyBefore, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records books lined up by themselves with the series' volume: an issue (<see cref="CatalogueMatchStates.Pending"/>) or none
    /// (<see cref="CatalogueMatchStates.None"/>); a book an admin matched or skipped meanwhile is left as it is
    /// </summary>
    Task RecordLinedUpAsync(SeriesCatalogueMatch volume, IReadOnlyList<(string BookId, string Number, string? IssueId)> books, CancellationToken cancellationToken = default);

    /// <summary>
    /// The library's series without a volume, by title, that a background search is due for: never searched, without a sure volume
    /// before <paramref name="retryNoneBefore"/> or under another title, or failed before <paramref name="retryFailedBefore"/>; no
    /// one-shots, none marked complete, none whose volume an admin forgot
    /// </summary>
    Task<List<VolumeSearchSeries>> ListVolumeSearchesAsync(string libraryId, DateTime retryFailedBefore, DateTime retryNoneBefore, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records a background search for the volume of a series (<see cref="VolumeSearchResults"/>) under its title, and with a
    /// <paramref name="volume"/> matches the series to it (<see cref="SeriesCatalogueMatch.ListOnly"/>) with its issues; nothing is
    /// matched when the series got a volume meanwhile
    /// </summary>
    Task SaveVolumeSearchAsync(string seriesId, string title, string result, SeriesCatalogueMatch? volume, IReadOnlyList<CatalogueIssue> issues,
        CancellationToken cancellationToken = default);

    /// <summary>A fetch that failed (<see cref="CatalogueMatchStates.Failed"/>), when the book still has that issue</summary>
    Task MarkFailedAsync(string bookId, string issueId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Fills the book's empty fields with the issue's details (the rules of <see cref="IIsbnLookupRepository.ApplyAsync"/>; an ISBN,
    /// a collected edition's, only while the book has none and it is not locked, as <c>MATCHED</c>), when the book still has that
    /// issue, and marks the match <see cref="CatalogueMatchStates.Applied"/>. Returns the filled fields, or null when the book is gone or
    /// matched to another issue meanwhile.
    /// </summary>
    Task<List<string>?> ApplyAsync(string bookId, string issueId, IsbnMetadataInput input, string? record, string? isbn, string? placeholderTitle,
        CancellationToken cancellationToken = default);
}
