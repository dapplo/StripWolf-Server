namespace StripWolf.Server.Contracts.StripWolf;

/// <summary>
/// A shelf (<c>GET /api/stripwolf/v1/shelves</c>): a named rule over series labels (Komga's sharing labels). A series is on it when
/// it has one of <see cref="LabelsAny"/>, none of <see cref="LabelsNone"/>, and lies in one of <see cref="LibraryIds"/> (empty: any
/// library). Users given shelves see only their series.
/// </summary>
/// <param name="UserIds">The users given this shelf (empty for non-admins)</param>
/// <param name="SeriesCount">How many of its series the caller can see</param>
public sealed record ShelfDto(
    string Id,
    string Name,
    IReadOnlyList<string> LabelsAny,
    IReadOnlyList<string> LabelsNone,
    IReadOnlyList<string> LibraryIds,
    IReadOnlyList<string> UserIds,
    int SeriesCount,
    DateTime CreatedDate,
    DateTime LastModifiedDate);

/// <summary>Body of <c>POST /api/stripwolf/v1/shelves</c>; labels are stored trimmed and in lower case</summary>
public sealed record ShelfCreationDto(string Name, IReadOnlyList<string> LabelsAny, IReadOnlyList<string>? LabelsNone = null, IReadOnlyList<string>? LibraryIds = null);

/// <summary>Body of <c>PATCH /api/stripwolf/v1/shelves/{id}</c>: null fields are kept</summary>
public sealed record ShelfUpdateDto(string? Name = null, IReadOnlyList<string>? LabelsAny = null, IReadOnlyList<string>? LabelsNone = null, IReadOnlyList<string>? LibraryIds = null);

/// <summary>
/// Body of <c>POST</c> and <c>DELETE /api/stripwolf/v1/shelves/{id}/series</c>: put series on the shelf (adds <see cref="Label"/>, one of
/// the shelf's wanted labels, the first when null) or take them off (removes all of its wanted labels)
/// </summary>
public sealed record ShelfSeriesDto(IReadOnlyList<string> SeriesIds, string? Label = null);

/// <summary>
/// <c>GET</c> and <c>PUT /api/stripwolf/v1/users/{id}/shelves</c>: the only shelves a user sees; empty: everything. Setting them replaces
/// the user's labelsAllow and labelsExclude with the shelves' labels.
/// </summary>
public sealed record UserShelvesDto(IReadOnlyList<string> ShelfIds);

/// <summary>
/// A series of the shelf that left the disk for good (<c>GET /api/stripwolf/v1/shelves/{id}/gone</c>): when a book with one of its
/// files' hashes is scanned again, the series it lands in gets <see cref="Labels"/> back and the record goes
/// </summary>
/// <param name="LibraryName">The library it was in (that library may be gone too)</param>
/// <param name="BookCount">How many of its books are known by hash (0: it cannot come back by itself)</param>
public sealed record GoneSeriesDto(string Id, string Title, string LibraryName, IReadOnlyList<string> Labels, int BookCount, DateTime GoneDate);
