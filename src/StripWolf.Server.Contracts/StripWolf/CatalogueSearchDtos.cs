using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Contracts.StripWolf;

/// <summary>
/// <c>GET /api/stripwolf/v1/books/{id}/catalogue-search</c> (admins, docs/stripwolf-api.md "ISBN lookup"): the editions of the
/// book's album that the national library of its language knows, found by title, for a person to pick from. Changes nothing.
/// </summary>
/// <param name="Query">What was searched for: the request's <c>title</c>, <c>series</c> and <c>number</c>, else the book's own values</param>
/// <param name="Catalogues">The catalogues searched, by the book's language (<c>DNB</c> German, <c>BNF</c> French, <c>KB</c> Dutch,
/// <c>METRON</c> (with a Metron account) and <c>LOC</c> English); empty when there is none for its language</param>
/// <param name="Candidates">The best editions, best first (at most 8)</param>
public sealed record CatalogueSearchDto(CatalogueSearchQueryDto Query, IReadOnlyList<string> Catalogues, IReadOnlyList<CatalogueCandidateDto> Candidates)
{
    /// <summary>The catalogues that could not be asked</summary>
    public IReadOnlyList<IsbnUnavailableCatalogueDto> Unavailable { get; init; } = [];
}

/// <summary>A catalogue search's words</summary>
/// <param name="Title">The album title searched for; empty when the book's name has none (then the series is searched, and only editions
/// with the book's number are listed)</param>
/// <param name="Series">The series, which only scores the editions found</param>
/// <param name="Number">The album number, which only scores the editions found</param>
public sealed record CatalogueSearchQueryDto(string Title, string? Series, string? Number);

/// <summary>An edition found by a catalogue search</summary>
/// <param name="Isbn">Its ISBN-13; empty for a record known only by <see cref="RecordId"/> (a Metron issue)</param>
/// <param name="Catalogue">The catalogue that knows it</param>
/// <param name="Score">How well it fits the search (higher is better; about 10 for the same title, +2 series, +3 number)</param>
public sealed record CatalogueCandidateDto(string Isbn, string Catalogue, string? Title, string? Series, string? Number, string? Publisher, DateOnly? ReleaseDate,
    string? Language, IReadOnlyList<AuthorDto> Authors, double Score)
{
    /// <summary>
    /// The catalogue's own id of a record found without its ISBN and details (a Metron issue: Metron's search lists only series,
    /// number and date); its details are at <c>GET /api/stripwolf/v1/catalogue-records/{catalogue}/{recordId}</c>. Null for an ISBN.
    /// </summary>
    public string? RecordId { get; init; }
}

/// <summary>
/// <c>GET /api/stripwolf/v1/isbn-lookup/{isbn}</c> (admins, docs/stripwolf-api.md "ISBN lookup"): what the catalogues of the ISBN's
/// country know about it, merged as an ISBN lookup would fill a book, without changing any book
/// </summary>
/// <param name="Isbn">The ISBN asked about; for a record asked about by its id (<c>GET /api/stripwolf/v1/catalogue-records/{catalogue}/{id}</c>)
/// the record's ISBN, empty for a single issue</param>
/// <param name="Found">Whether a catalogue knows the ISBN (the other values are empty otherwise)</param>
/// <param name="FieldSources">The catalogue each value came from (<c>title</c>, <c>number</c>, <c>releaseDate</c>, <c>summary</c>,
/// <c>authors</c>, <c>seriesPublisher</c>, <c>seriesLanguage</c>, <c>links</c>)</param>
public sealed record CatalogueDetailsDto(string Isbn, bool Found, string? Title, string? Series, string? Number, string? Publisher, DateOnly? ReleaseDate,
    string? Summary, string? Language, IReadOnlyList<AuthorDto> Authors, IReadOnlyList<WebLinkDto> Links, IReadOnlyDictionary<string, string> FieldSources)
{
    /// <summary>The catalogues that could not be asked</summary>
    public IReadOnlyList<IsbnUnavailableCatalogueDto> Unavailable { get; init; } = [];
}
