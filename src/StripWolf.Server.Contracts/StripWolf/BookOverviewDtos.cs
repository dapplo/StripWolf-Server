using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Contracts.StripWolf;

/// <summary>
/// <c>GET /api/stripwolf/v1/books/{id}/overview[?readlist_id=]</c>: what a book screen shows, in one answer (docs/stripwolf-api.md).
/// </summary>
/// <param name="Book">The book, as <c>GET books/{id}</c></param>
/// <param name="SeriesMetadata">Its series' details, for what the book has none of its own (publisher, reading direction)</param>
/// <param name="PreviousId">The book before it in the series, or in the read list of the query; null for the first</param>
/// <param name="NextId">The book after it; null for the last</param>
/// <param name="ReadLists">The read lists that hold it</param>
/// <param name="Bookmarks">The caller's bookmarks in it, in page order</param>
/// <param name="Marks">The caller's marks on the book and on its series ("want to read", set aside)</param>
public sealed record BookOverviewDto(
    BookDto Book,
    SeriesMetadataDto? SeriesMetadata,
    string? PreviousId,
    string? NextId,
    IReadOnlyList<BookReadListDto> ReadLists,
    IReadOnlyList<PageBookmarkDto> Bookmarks,
    IReadOnlyList<ReadingMarkDto> Marks)
{
    /// <summary>What its cover is made from, as <c>GET books/{id}/cover</c>; null for a book without pages</summary>
    public BookCoverDto? Cover { get; init; }

    /// <summary>The state of its CBZ, as <c>GET books/{id}/conversion</c>; null for a book that is not converted</summary>
    public ConversionStatusDto? Conversion { get; init; }

    /// <summary>What the caller may do with its file, as <c>GET books/{id}/file-state</c>; null without the UPLOAD role</summary>
    public BookFileStateDto? File { get; init; }

    /// <summary>The title of the book it replaces (<see cref="BookFileStateDto.Supersedes"/>)</summary>
    public string? SupersedesTitle { get; init; }

    /// <summary>The title of the book that replaced it (<see cref="BookFileStateDto.SupersededBy"/>)</summary>
    public string? SupersededByTitle { get; init; }
}

/// <summary>A read list that holds a book, as a book screen links to it</summary>
/// <param name="Id">The read list</param>
/// <param name="Name">Its name</param>
public sealed record BookReadListDto(string Id, string Name);
