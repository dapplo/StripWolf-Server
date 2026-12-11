namespace StripWolf.Server.Contracts.Komga;

/// <summary>
/// The event names of Komga's server-sent events (<c>GET /sse/v1/events</c>, Komga's <c>SseController</c>). The data of each event is
/// one of the DTOs below, as JSON.
/// </summary>
public static class SseEventNames
{
    public const string LibraryAdded = "LibraryAdded";
    public const string LibraryChanged = "LibraryChanged";
    public const string LibraryDeleted = "LibraryDeleted";
    public const string SeriesAdded = "SeriesAdded";
    public const string SeriesChanged = "SeriesChanged";
    public const string SeriesDeleted = "SeriesDeleted";
    public const string BookAdded = "BookAdded";
    public const string BookChanged = "BookChanged";
    public const string BookDeleted = "BookDeleted";
    public const string ReadListAdded = "ReadListAdded";
    public const string ReadListChanged = "ReadListChanged";
    public const string ReadListDeleted = "ReadListDeleted";
    public const string CollectionAdded = "CollectionAdded";
    public const string CollectionChanged = "CollectionChanged";
    public const string CollectionDeleted = "CollectionDeleted";
    public const string ReadProgressChanged = "ReadProgressChanged";
    public const string ReadProgressDeleted = "ReadProgressDeleted";
    public const string ReadProgressSeriesChanged = "ReadProgressSeriesChanged";
    public const string ReadProgressSeriesDeleted = "ReadProgressSeriesDeleted";
    public const string TaskQueueStatus = "TaskQueueStatus";
    public const string SessionExpired = "SessionExpired";
}

/// <summary>Data of <c>LibraryAdded</c>, <c>LibraryChanged</c>, <c>LibraryDeleted</c></summary>
public sealed record LibrarySseDto(string LibraryId);

/// <summary>Data of <c>SeriesAdded</c>, <c>SeriesChanged</c>, <c>SeriesDeleted</c></summary>
public sealed record SeriesSseDto(string SeriesId, string LibraryId);

/// <summary>Data of <c>BookAdded</c>, <c>BookChanged</c>, <c>BookDeleted</c></summary>
public sealed record BookSseDto(string BookId, string SeriesId, string LibraryId);

/// <summary>Data of <c>ReadListAdded</c>, <c>ReadListChanged</c>, <c>ReadListDeleted</c></summary>
public sealed record ReadListSseDto(string ReadListId, IReadOnlyList<string> BookIds);

/// <summary>Data of <c>CollectionAdded</c>, <c>CollectionChanged</c>, <c>CollectionDeleted</c></summary>
public sealed record CollectionSseDto(string CollectionId, IReadOnlyList<string> SeriesIds);

/// <summary>Data of <c>ReadProgressChanged</c>, <c>ReadProgressDeleted</c> (sent only to that user)</summary>
public sealed record ReadProgressSseDto(string BookId, string UserId);

/// <summary>Data of <c>ReadProgressSeriesChanged</c>, <c>ReadProgressSeriesDeleted</c> (sent only to that user)</summary>
public sealed record ReadProgressSeriesSseDto(string SeriesId, string UserId);

/// <summary>Data of <c>TaskQueueStatus</c> (admins only): queued and running background tasks, by type</summary>
public sealed record TaskQueueSseDto(int Count, IReadOnlyDictionary<string, int> CountByType);

/// <summary>Data of <c>SessionExpired</c> (sent only to that user, then the stream ends)</summary>
public sealed record SessionExpiredSseDto(string UserId);
