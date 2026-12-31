namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>SeriesRepository</c></summary>
public interface ISeriesRepository
{
    /// <summary>
    /// <c>GET /api/v1/series</c>, <c>POST /api/v1/series/list</c>: condition, full-text search, paging and Komga sorts.
    /// With a full-text search and no sort the result is sorted by relevance (as Komga).
    /// </summary>
    Task<ResultPage<Series>> SearchAsync(SearchRequest search, string userId, LibraryAccess access, PageRequest page, CancellationToken cancellationToken = default);

    /// <summary><c>GET /api/v1/series/latest</c>: sorted by lastModified desc</summary>
    Task<ResultPage<Series>> LatestAsync(SearchCondition? filter, string userId, LibraryAccess access, PageRequest page, CancellationToken cancellationToken = default);

    /// <summary><c>GET /api/v1/series/new</c>: sorted by created desc, only the series added after <paramref name="since"/> (UTC) when given</summary>
    Task<ResultPage<Series>> NewAsync(SearchCondition? filter, string userId, LibraryAccess access, PageRequest page, CancellationToken cancellationToken = default, DateTime? since = null);

    /// <summary><c>GET /api/v1/series/updated</c>: modified after creation (with <paramref name="since"/>, UTC: modified after it, but added before, as <see cref="NewAsync"/> has the rest), sorted by lastModified desc</summary>
    Task<ResultPage<Series>> UpdatedAsync(SearchCondition? filter, string userId, LibraryAccess access, PageRequest page, CancellationToken cancellationToken = default, DateTime? since = null);

    /// <summary>One series, null when it does not exist or is not accessible</summary>
    Task<Series?> GetAsync(string seriesId, string userId, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>Several series by id (inaccessible or unknown ids are left out), in no particular order</summary>
    Task<List<Series>> GetManyAsync(IReadOnlyCollection<string> seriesIds, string userId, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>The library id of an accessible series (for permission checks), null otherwise</summary>
    Task<string?> GetLibraryIdAsync(string seriesId, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary><c>POST /api/v1/series/list/alphabetical-groups</c>: count of series per lower-cased first character of the sort title</summary>
    Task<List<GroupCount>> AlphabeticalGroupsAsync(SearchRequest search, string userId, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>Count of series per folder they lie directly in (relative to the library folder, "" at the top)</summary>
    Task<List<SeriesFolderCount>> FolderGroupsAsync(SearchRequest search, string userId, LibraryAccess access, CancellationToken cancellationToken = default);
}
