using System.Text.Json.Serialization;

namespace StripWolf.Server.Web.Events;

/// <summary>Komga's server-sent event names (<c>/sse/v1/events</c>); both APIs send them with the same data</summary>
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

public sealed record LibrarySseDto(string LibraryId);

public sealed record SeriesSseDto(string SeriesId, string LibraryId);

public sealed record BookSseDto(string BookId, string SeriesId, string LibraryId);

public sealed record ReadListSseDto(string ReadListId, IReadOnlyList<string> BookIds);

public sealed record CollectionSseDto(string CollectionId, IReadOnlyList<string> SeriesIds);

public sealed record ReadProgressSseDto(string BookId, string UserId);

public sealed record ReadProgressSeriesSseDto(string SeriesId, string UserId);

public sealed record TaskQueueSseDto(int Count, IReadOnlyDictionary<string, int> CountByType);

public sealed record SessionExpiredSseDto(string UserId);

/// <summary>The data of the StripWolf-only events (scan progress), written by the StripWolf API adapter in its own contract</summary>
public interface IStripWolfEventFormat
{
    string ScanProgress(ScanProgressInfo progress);
}

/// <summary>Source-generated JSON of Komga's event data and of the error body (camelCase, nulls written)</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(LibrarySseDto))]
[JsonSerializable(typeof(SeriesSseDto))]
[JsonSerializable(typeof(BookSseDto))]
[JsonSerializable(typeof(ReadListSseDto))]
[JsonSerializable(typeof(CollectionSseDto))]
[JsonSerializable(typeof(ReadProgressSseDto))]
[JsonSerializable(typeof(ReadProgressSeriesSseDto))]
[JsonSerializable(typeof(TaskQueueSseDto))]
[JsonSerializable(typeof(SessionExpiredSseDto))]
[JsonSerializable(typeof(Infrastructure.ErrorBody))]
public sealed partial class WebJsonContext : JsonSerializerContext;
