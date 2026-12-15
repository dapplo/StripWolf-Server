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
