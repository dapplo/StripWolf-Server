namespace StripWolf.Server.Contracts.StripWolf;

/// <summary>
/// A shelf (<c>GET /api/stripwolf/v1/shelves</c>): a named rule over series labels (Komga's sharing labels), genres and tags. A
/// series is on it when it has one of <see cref="LabelsAny"/>, <see cref="GenresAny"/> or <see cref="TagsAny"/>, none of
/// <see cref="LabelsNone"/>, <see cref="GenresNone"/> and <see cref="TagsNone"/> (leaving out always wins), and lies in one of
/// <see cref="LibraryIds"/> (empty: any library). Tags count the series' own and its books' tags. Users given shelves see only
/// their series. Series can be put on a shelf by hand only when it has a wanted label (<see cref="LabelsAny"/> not empty).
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
    DateTime LastModifiedDate)
{
    /// <summary>A series with one of these genres is on the shelf (since 2.2.0)</summary>
    public IReadOnlyList<string> GenresAny { get; init; } = [];

    /// <summary>A series with one of these genres is never on the shelf (since 2.2.0)</summary>
    public IReadOnlyList<string> GenresNone { get; init; } = [];

    /// <summary>A series with one of these tags, its own or a book's, is on the shelf (since 2.2.0)</summary>
    public IReadOnlyList<string> TagsAny { get; init; } = [];

    /// <summary>A series with one of these tags, its own or a book's, is never on the shelf (since 2.2.0)</summary>
    public IReadOnlyList<string> TagsNone { get; init; } = [];
}
