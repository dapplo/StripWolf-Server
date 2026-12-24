using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Contracts.Admin;

/// <summary>
/// <c>GET /api/stripwolf/v1/admin/series/{id}/catalogue-match/volumes?catalogue=&amp;name=</c> (docs/stripwolf-api.md, "Find in catalogue"): the
/// volumes (series of Metron or the Grand Comics Database) named like the series, best first, with the one that fits by name and year or issue numbers
/// </summary>
/// <param name="Catalogue">The catalogue searched: the request's, else the one that suits the series (<c>METRON</c> or <c>GCD</c>)</param>
/// <param name="Catalogues">The catalogues that can be asked now</param>
/// <param name="Name">The name searched for: the request's <c>name</c>, else the series title without its year</param>
/// <param name="Year">The year in the series title or the name ("Batman (2016)"), which picks the volume that began then</param>
/// <param name="CanSearch">The catalogue can be asked (Metron: the server has an account); otherwise the list is empty</param>
/// <param name="SuggestedId">The volume that fits, or null</param>
/// <param name="Matched">The volume the series is matched to, or null</param>
public sealed record SeriesVolumesDto(string Catalogue, List<string> Catalogues, string Name, int? Year, bool CanSearch, List<CatalogueVolumeDto> Volumes, string? SuggestedId, SeriesCatalogueMatchDto? Matched,
    List<IsbnUnavailableCatalogueDto> Unavailable);

/// <summary>A volume of a catalogue (a series of Metron or the Grand Comics Database)</summary>
/// <param name="Catalogue"><c>METRON</c> or <c>GCD</c></param>
/// <param name="Name">Its name without the year it began</param>
/// <param name="Type">As the catalogue says ("Single Issue", "Limited Series", "Trade Paperback", "One-Shot", "album"), or null</param>
/// <param name="Binding">How its issues are bound, which tells the editions of a series apart ("Softcover"), or null</param>
/// <param name="Language">ISO 639-1, or null when the catalogue does not say</param>
/// <param name="Url">Its page in the catalogue, or null</param>
public sealed record CatalogueVolumeDto(string Catalogue, string Id, string Name, int? YearBegan, int? YearEnd, int IssueCount, string? Publisher, string? Type,
    string? Binding = null, string? Language = null, string? Url = null);

/// <summary>The volume a series is matched to: its books are lined up with its issues by number, also books that come later</summary>
/// <param name="Automatic">The server found it by the series' name and uses only its issue list; its books are lined up once an admin applies a match</param>
public sealed record SeriesCatalogueMatchDto(string Catalogue, string VolumeId, string VolumeName, int? YearBegan, DateTime MatchedDate, bool Automatic = false);

/// <summary>An issue of a volume, as its issue list gives it</summary>
/// <param name="ImageUrl">Its cover on the catalogue's image host; the browser shows it through <c>GET admin/catalogue-covers?url=</c></param>
public sealed record CatalogueIssueDto(string Id, string Number, DateOnly? CoverDate, string? ImageUrl);

/// <summary>
/// <c>GET /api/stripwolf/v1/admin/series/{id}/catalogue-match/issues?catalogue=&amp;volume_id=</c>: the series' books lined up with the volume's
/// issues by number; changes nothing
/// </summary>
/// <param name="IssueCount">How many issues the volume has</param>
/// <param name="Books">The series' books in their order</param>
/// <param name="Missing">The volume's issues no book of the series has</param>
public sealed record SeriesMatchPreviewDto(string Catalogue, string VolumeId, int IssueCount, List<SeriesMatchRowDto> Books, List<CatalogueIssueDto> Missing,
    SeriesCatalogueMatchDto? Matched, List<IsbnUnavailableCatalogueDto> Unavailable);

/// <summary>A book of the overview</summary>
/// <param name="Issue">The issue with the book's number, or null</param>
/// <param name="Reason">Why it has none or is unsure: <c>NO_NUMBER</c>, <c>NO_ISSUE</c> (the volume has no such number),
/// <c>SAME_NUMBER</c> (another book of the series has it too); null for a sure match</param>
/// <param name="Fills">The book's fields a match fills: <c>title</c> (still the file name's), <c>releaseDate</c>, <c>summary</c>,
/// <c>authors</c> (empty); what the issue has of them is known once its details are fetched</param>
/// <param name="Ticked">Matched when the overview is applied as it is</param>
/// <param name="Current">The book's match now, or null</param>
public sealed record SeriesMatchRowDto(string BookId, string Name, string Number, string Title, DateOnly? ReleaseDate, string? ThumbnailId, CatalogueIssueDto? Issue,
    string? Reason, List<string> Fills, bool Ticked, BookCatalogueMatchDto? Current);

/// <summary>A book's match</summary>
/// <param name="State"><c>PENDING</c> (details still to fill in), <c>APPLIED</c>, <c>FAILED</c> (tried again), <c>NONE</c> (no issue with
/// its number), <c>SKIPPED</c> (left out by an admin)</param>
/// <param name="Fields">What the issue's details filled</param>
/// <param name="ByPerson">An admin ticked it (else it was matched by number when it came)</param>
public sealed record BookCatalogueMatchDto(string Catalogue, string VolumeId, string IssueId, string State, List<string> Fields, bool ByPerson);

/// <summary>
/// Body of <c>POST /api/stripwolf/v1/admin/series/{id}/catalogue-match</c>: the volume and every book of the overview, each with its
/// issue, or without one to leave it out (it is then never matched by itself)
/// </summary>
public sealed record SeriesMatchApplyDto(CatalogueVolumeDto Volume, List<SeriesMatchPickDto> Books);

public sealed record SeriesMatchPickDto(string BookId, string? IssueId);

/// <summary>What the match did</summary>
/// <param name="Matched">Books matched to an issue</param>
/// <param name="Pending">Of those, the books whose issue's details are fetched and filled in now, a few seconds each</param>
/// <param name="Skipped">Books left out</param>
public sealed record SeriesMatchResultDto(int Matched, int Pending, int Skipped);

/// <summary>
/// <c>GET /api/stripwolf/v1/admin/series/{id}/catalogue-match/titles</c>: for a German, French or Dutch series, each book with the best
/// album the background title search found for it (also the unsure ones the search did not take), for an admin to pick
/// </summary>
/// <param name="Languages">The series' languages (its own, else its library's naming languages)</param>
/// <param name="Catalogues">The national libraries searched (<c>DNB</c>, <c>BNF</c>, <c>KB</c>); empty for a series in another
/// language: it is matched by volume (<c>volumes</c>, <c>issues</c>) instead</param>
/// <param name="SearchesInBackground">The library searches its books by title (option <c>matchIsbnByTitle</c>)</param>
/// <param name="LooksUpDetails">The library fills details by ISBN (option <c>lookupIsbnMetadata</c>)</param>
public sealed record SeriesTitleReviewDto(List<string> Languages, List<string> Catalogues, bool SearchesInBackground, bool LooksUpDetails, List<SeriesTitleRowDto> Books);

/// <summary>A book and its title search</summary>
/// <param name="Isbn">The book's ISBN now, empty without one</param>
/// <param name="IsbnSource">Where it came from (<c>COMICINFO</c>, <c>BARCODE</c>, <c>OCR</c>, <c>USER</c>, <c>MATCHED</c>), or null</param>
/// <param name="Result">The title search's result: <c>MATCHED</c>, <c>NONE</c> (not sure enough), <c>SKIPPED</c> (nothing to search),
/// <c>FAILED</c>; null when never searched</param>
/// <param name="CandidateIsbn">The best album found, also when it was not sure enough; its details: <c>GET /api/stripwolf/v1/isbn-lookup/{isbn}</c></param>
/// <param name="Score">Its score (a sure match has 14 or more)</param>
public sealed record SeriesTitleRowDto(string BookId, string Name, string Number, string Title, string? ThumbnailId, string Isbn, string? IsbnSource, string? Result,
    string? CandidateIsbn, double? Score, DateTime? SearchedDate);

/// <summary>Body of <c>POST /api/stripwolf/v1/admin/series/{id}/catalogue-match/titles</c>: the books whose candidate to take</summary>
public sealed record SeriesTitleApplyDto(List<SeriesTitlePickDto> Books);

public sealed record SeriesTitlePickDto(string BookId, string Isbn);

/// <summary>How many books took their ISBN (a book that got one meanwhile keeps it)</summary>
public sealed record SeriesTitleResultDto(int Applied);
