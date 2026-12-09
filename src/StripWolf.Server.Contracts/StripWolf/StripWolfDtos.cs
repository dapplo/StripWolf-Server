using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Contracts.StripWolf;

/// <summary>
/// <c>GET /api/stripwolf/v1/capabilities</c>: lets a client detect this server and its optional features.
/// </summary>
/// <param name="Server">Always <c>StripWolf</c></param>
/// <param name="Version">The server version (same as <c>actuator/info</c>)</param>
/// <param name="Api">The StripWolf extension API version (1)</param>
/// <param name="Features">Feature flags, see <see cref="StripWolfFeatures"/></param>
public sealed record CapabilitiesDto(string Server, string Version, int Api, IReadOnlyList<string> Features);

/// <summary>Feature flags of <see cref="CapabilitiesDto"/></summary>
public static class StripWolfFeatures
{
    public const string Sync = "sync";
    public const string LibrarySeries = "librarySeries";
    public const string ThumbnailBatch = "thumbnailBatch";
    public const string ReadProgressBatch = "readProgressBatch";
}

/// <summary>
/// <c>GET /api/stripwolf/v1/sync?since={cursor}</c>: what changed for the caller after <c>since</c>.
/// When <see cref="Resync"/> is true (no cursor, or a cursor older than the retained change log), the lists are empty and
/// the client must reload everything (e.g. with <c>libraries/{id}/series</c>) and continue with <see cref="Cursor"/>.
/// When <see cref="HasMore"/> is true, call again with <see cref="Cursor"/> right away.
/// </summary>
public sealed record SyncResponseDto
{
    public long Cursor { get; init; }
    public bool HasMore { get; init; }
    public bool Resync { get; init; }
    public IReadOnlyList<SeriesDto> Series { get; init; } = [];
    public IReadOnlyList<BookDto> Books { get; init; } = [];
    public IReadOnlyList<SyncReadProgressDto> ReadProgress { get; init; } = [];
    public IReadOnlyList<ReadListDto> ReadLists { get; init; } = [];
    public IReadOnlyList<CollectionDto> Collections { get; init; } = [];
    public SyncDeletedDto Deleted { get; init; } = new();
}

/// <summary>The caller's progress on one book</summary>
public sealed record SyncReadProgressDto(string BookId, ReadProgressDto Progress);

/// <summary>Ids that were deleted (or became invisible to the caller); <see cref="ReadProgress"/> holds book ids whose progress was removed</summary>
public sealed record SyncDeletedDto
{
    public IReadOnlyList<string> Series { get; init; } = [];
    public IReadOnlyList<string> Books { get; init; } = [];
    public IReadOnlyList<string> ReadProgress { get; init; } = [];
    public IReadOnlyList<string> ReadLists { get; init; } = [];
    public IReadOnlyList<string> Collections { get; init; } = [];
}

/// <summary><c>GET /api/stripwolf/v1/libraries/{id}/series</c>: the whole library as compact rows, plus the sync cursor to continue from</summary>
public sealed record LibrarySeriesListDto(string LibraryId, long Cursor, IReadOnlyList<LibrarySeriesRowDto> Series);

/// <summary>
/// One series in compact form.
/// </summary>
/// <param name="Id">Series id</param>
/// <param name="Title">metadata.title</param>
/// <param name="TitleSort">metadata.titleSort</param>
/// <param name="Books">booksCount</param>
/// <param name="Read">booksReadCount of the caller</param>
/// <param name="InProgress">booksInProgressCount of the caller</param>
/// <param name="LastModified">lastModified of the series</param>
/// <param name="CoverETag">ETag of the cover thumbnail (the thumbnail id), null when there is none yet</param>
/// <param name="Oneshot">oneshot</param>
public sealed record LibrarySeriesRowDto(
    string Id,
    string Title,
    string TitleSort,
    int Books,
    int Read,
    int InProgress,
    DateTime LastModified,
    string? CoverETag,
    bool Oneshot);

/// <summary><c>PUT /api/stripwolf/v1/read-progress</c>: several progress updates; each wins only if its timestamp is newer (last writer wins)</summary>
public sealed record ReadProgressBatchRequestDto(IReadOnlyList<ReadProgressBatchItemDto> Items);

/// <summary>
/// One update: <see cref="Page"/> (1-based) or <see cref="Completed"/> true, like <c>ReadProgressUpdateDto</c>;
/// <see cref="Deleted"/> true removes the progress (marks unread). <see cref="Timestamp"/> is when the client made the change.
/// </summary>
public sealed record ReadProgressBatchItemDto(
    string BookId,
    int? Page,
    bool? Completed,
    DateTime Timestamp,
    bool Deleted = false,
    string? DeviceId = null,
    string? DeviceName = null);

/// <summary>The outcome of each item, in request order</summary>
public sealed record ReadProgressBatchResponseDto(IReadOnlyList<ReadProgressBatchResultDto> Results);

/// <summary>
/// Outcome of one item: <c>applied</c>, <c>stale</c> (the server has a newer change; <see cref="Current"/> holds it),
/// <c>notFound</c> (no such book for the caller) or <c>invalid</c> (bad page). <see cref="Current"/> is the progress after the
/// operation (null when unread).
/// </summary>
public sealed record ReadProgressBatchResultDto(string BookId, string Status, ReadProgressDto? Current);

/// <summary>Status values of <see cref="ReadProgressBatchResultDto"/></summary>
public static class ReadProgressBatchStatus
{
    public const string Applied = "applied";
    public const string Stale = "stale";
    public const string NotFound = "notFound";
    public const string Invalid = "invalid";
}

/// <summary>
/// <c>POST /api/stripwolf/v1/thumbnails</c>: covers of several series or books (<see cref="Kind"/> <c>series</c> or <c>book</c>).
/// Items whose <see cref="ThumbnailBatchItemDto.ETag"/> still matches are skipped by the server.
/// </summary>
public sealed record ThumbnailBatchRequestDto(string Kind, IReadOnlyList<ThumbnailBatchItemDto> Items);

/// <summary>One requested cover and the ETag the client already has (if any)</summary>
public sealed record ThumbnailBatchItemDto(string Id, string? ETag);

/// <summary>
/// Describes one cover in a thumbnail batch response (the host decides the framing, e.g. a JSON header per entry followed by
/// <see cref="Length"/> bytes). <see cref="Status"/>: <c>ok</c>, <c>notModified</c> or <c>notFound</c>.
/// </summary>
public sealed record ThumbnailBatchEntryDto(string Id, string Status, string? ETag, string? MediaType, long Length);
