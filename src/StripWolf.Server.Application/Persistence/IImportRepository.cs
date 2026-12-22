using StripWolf.Formats.Quality;

namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>ImportRepository</c> (docs/imports.md)</summary>
public interface IImportRepository
{
    Task<List<ImportFolder>> ListFoldersAsync(CancellationToken cancellationToken = default);

    Task<ImportFolder?> GetFolderAsync(string libraryId, CancellationToken cancellationToken = default);

    /// <summary>Adds or changes the import folder of a library</summary>
    Task<ImportFolder> SaveFolderAsync(string libraryId, string path, string mode, IReadOnlyList<string> cleanUp, CancellationToken cancellationToken = default);

    /// <summary>Removes the import folder of a library; its items and journal go with it (the files stay where they are)</summary>
    Task<bool> DeleteFolderAsync(string libraryId, CancellationToken cancellationToken = default);

    /// <summary>Counts of each folder's items by state, and its originals kept</summary>
    Task<Dictionary<string, ImportCounts>> CountsAsync(CancellationToken cancellationToken = default);

    /// <summary>The items of a library (every library when null), of the given states (all when empty), newest change first</summary>
    Task<List<ImportItem>> ListItemsAsync(string? libraryId, IReadOnlyCollection<string> states, int limit, CancellationToken cancellationToken = default);

    Task<ImportItem?> GetItemAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>The item of a file still in the import folder (an open state), by its relative path</summary>
    Task<Dictionary<string, ImportItem>> OpenItemsAsync(string libraryId, CancellationToken cancellationToken = default);

    /// <summary>Stores a new item (its id and dates are set here)</summary>
    Task<ImportItem> AddItemAsync(ImportItem item, CancellationToken cancellationToken = default);

    /// <summary>Saves an item's state, plan and paths (its last change date is set here)</summary>
    Task<ImportItem> UpdateItemAsync(ImportItem item, CancellationToken cancellationToken = default);

    Task DeleteItemsAsync(IReadOnlyCollection<long> ids, CancellationToken cancellationToken = default);

    /// <summary>Placed and cleaned-up items whose file is still kept in <c>.imported</c>, put there before <paramref name="before"/> (all when null)</summary>
    Task<List<ImportItem>> KeptOriginalsAsync(string? libraryId, DateTime? before, CancellationToken cancellationToken = default);

    /// <summary>Records a file operation of an item</summary>
    Task AddOperationAsync(long itemId, string kind, string source, string? destination, string? hash, CancellationToken cancellationToken = default);

    Task<List<ImportOperation>> OperationsAsync(long itemId, CancellationToken cancellationToken = default);

    /// <summary>Marks the operations of an item as undone</summary>
    Task UndoOperationsAsync(long itemId, CancellationToken cancellationToken = default);

    /// <summary>The series of a library a file may join (not one-shots, not deleted), with their urls</summary>
    Task<List<(ImportSeriesCandidate Candidate, string Url)>> SeriesAsync(string libraryId, CancellationToken cancellationToken = default);

    /// <summary>
    /// A one-shot series of a library (not deleted) with the file of its book, which an admin may pick as the series of an imported file:
    /// the file then starts a series folder of that title and the one-shot joins it (docs/imports.md); null when it is none
    /// </summary>
    Task<ImportOneshot?> OneshotAsync(string libraryId, string seriesId, CancellationToken cancellationToken = default);

    /// <summary>The one-shot series of a library (not deleted) with the file of their book</summary>
    Task<List<ImportOneshot>> OneshotsAsync(string libraryId, CancellationToken cancellationToken = default);

    /// <summary>The numbers of a series' books (from ComicInfo or edits, else from the file names), not normalized</summary>
    Task<List<string>> NumbersAsync(string seriesId, CancellationToken cancellationToken = default);

    /// <summary>The books of a series (not deleted) with their numbers as <see cref="NumbersAsync"/> reads them</summary>
    Task<List<(string BookId, string Number)>> NumberedBooksAsync(string seriesId, CancellationToken cancellationToken = default);

    /// <summary>A book of the library (not deleted) with this file hash, else with this ISBN; null when none</summary>
    Task<(string BookId, string Reason)?> FindDuplicateAsync(string libraryId, string hash, string? isbn, CancellationToken cancellationToken = default);

    /// <summary>A book of a library (not deleted) as an import compares itself with it and replaces it; its quality only when it is analyzed</summary>
    Task<ImportLibraryBook?> LibraryBookAsync(string bookId, CancellationToken cancellationToken = default);

    /// <summary>Deletes placed items whose original is gone, changed before <paramref name="before"/></summary>
    Task<int> PruneAsync(DateTime before, CancellationToken cancellationToken = default);
}

/// <summary>A one-shot series of a library with its book (<see cref="IImportRepository.OneshotAsync"/>)</summary>
/// <param name="Title">The series' title as the library shows it (an admin's edit included)</param>
/// <param name="BookUrl">The book's file (in the library's root or one-shots folder)</param>
public sealed record ImportOneshot(string SeriesId, string Title, string BookId, string BookUrl);

/// <summary>A book of a library an imported file duplicates (<see cref="IImportRepository.LibraryBookAsync"/>)</summary>
/// <param name="Url">The book's file</param>
/// <param name="SeriesTitle">The series' title as the library shows it</param>
/// <param name="SeriesUrl">The series' folder</param>
/// <param name="Number">The number as the import compares it (ComicInfo or an edit, else from the file name)</param>
/// <param name="MediaType">The analyzed media type (<c>application/pdf</c> ...), empty before the analysis</param>
/// <param name="Quality">Measured from its analyzed pages; null when it is not analyzed</param>
public sealed record ImportLibraryBook(string Id, string LibraryId, string Url, long FileSize, string SeriesId, string SeriesTitle, string SeriesUrl, bool Oneshot,
    string? Title, string? Number, string MediaType, BookQuality? Quality)
{
    /// <summary>The analysis status (<c>READY</c> ...), empty before the analysis</summary>
    public string MediaStatus { get; init; } = "";
}
