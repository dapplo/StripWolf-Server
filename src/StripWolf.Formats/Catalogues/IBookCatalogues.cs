using StripWolf.Formats.Identifiers;


namespace StripWolf.Formats.Catalogues;

/// <summary>
/// Port to the online book catalogues (docs/isbn-lookup.md): asks one catalogue about one ISBN, paced and rate limited per catalogue.
/// Implemented by the Catalogues adapter.
/// </summary>
public interface IBookCatalogues
{
    /// <summary>The configured catalogue lists by ISBN registration group</summary>
    IsbnSourceGroups Groups { get; }

    /// <summary>The catalogues to ask about <paramref name="code"/> (an ISBN-13, or an issue UPC: <see cref="IssueCodes"/>), in order</summary>
    IReadOnlyList<string> SourcesFor(string code);

    /// <summary>Every catalogue that may be asked (the ISBN lists' and, while it is configured, Metron)</summary>
    IReadOnlyList<string> InUse { get; }

    /// <summary>Whether books without an ISBN are looked up by the UPC of their barcode (a Metron account is configured)</summary>
    bool LooksUpUpcs { get; }

    /// <summary>When the catalogue may be asked again after a rate limit, or null when it may be asked now</summary>
    DateTimeOffset? BlockedUntil(string source);

    /// <summary>Asks <paramref name="source"/> about <paramref name="isbn"/> (ISBN-13 digits, or an issue UPC for Metron)</summary>
    Task<CatalogueAnswer> LookupAsync(string source, string isbn, CancellationToken cancellationToken);

    /// <summary>The health of every catalogue in use (also those not asked yet)</summary>
    IReadOnlyList<CatalogueHealth> Health();

    /// <summary>
    /// Searches <paramref name="source"/> (one of <see cref="CatalogueSearchSources"/>: DNB, BnF, KB, Metron, LoC) by title, Metron by
    /// series and number (docs/isbn-lookup.md, "Fetch details"): the records it finds, unscored. Paced and rate limited like the ISBN
    /// lookups of the same catalogue.
    /// </summary>
    Task<CatalogueSearchAnswer> SearchAsync(string source, CatalogueSearchQuery query, CancellationToken cancellationToken);

    /// <summary>Whether <paramref name="source"/> can be searched now: Metron only while an account is configured</summary>
    bool CanSearch(string source);

    /// <summary>
    /// Whether <paramref name="source"/> may be asked often, by work nobody waits for: the Grand Comics Database only with an account
    /// (without one it answers a few requests an hour, which are left to people), the others as <see cref="CanSearch"/>
    /// </summary>
    bool CanSearchInBackground(string source) => CanSearch(source);

    /// <summary>
    /// The full record of a search hit known by the catalogue's own id (<see cref="CatalogueHit.RecordId"/>: a Metron issue), as one
    /// hit with the edition's ISBNs (empty for a single issue); <see cref="CatalogueOutcome.NotFound"/> for an unknown id or catalogue
    /// </summary>
    Task<CatalogueSearchAnswer> RecordAsync(string source, string recordId, CancellationToken cancellationToken);

    /// <summary>
    /// The volumes of <paramref name="source"/> (Metron's series) whose name has the words of <paramref name="name"/>
    /// (docs/isbn-lookup.md, "Find in catalogue"), unranked; nothing without a Metron account. Paced like the lookups.
    /// </summary>
    Task<CatalogueListAnswer<CatalogueVolume>> SearchVolumesAsync(string source, string name, CancellationToken cancellationToken);

    /// <summary>
    /// The volumes as <see cref="SearchVolumesAsync(string, string, CancellationToken)"/> finds them, only those of
    /// <paramref name="filter"/> where the catalogue can tell (the Grand Comics Database; Metron has English volumes only)
    /// </summary>
    Task<CatalogueListAnswer<CatalogueVolume>> SearchVolumesAsync(string source, string name, CatalogueVolumeFilter filter, CancellationToken cancellationToken) =>
        SearchVolumesAsync(source, name, cancellationToken);

    /// <summary>Every issue of a volume (a Metron series), in a few paced requests; all or nothing</summary>
    Task<CatalogueListAnswer<CatalogueIssue>> IssuesAsync(string source, string volumeId, CancellationToken cancellationToken);

    /// <summary>A cover image of the catalogue (an issue's <see cref="CatalogueIssue.ImageUrl"/>), bounded; null for another host or when it cannot be read</summary>
    Task<byte[]?> CoverImageAsync(string source, string url, CancellationToken cancellationToken);
}

/// <summary>What a catalogue answered for a list (volumes, issues, search hits)</summary>
public sealed record CatalogueListAnswer<T>(CatalogueOutcome Outcome, IReadOnlyList<T> Items, DateTimeOffset? RetryAfter = null, string? Problem = null);

/// <summary>What a catalogue search answered</summary>
/// <param name="Outcome"><see cref="CatalogueOutcome.Found"/> with hits, <see cref="CatalogueOutcome.NotFound"/> without, or why it could not be asked</param>
public sealed record CatalogueSearchAnswer(CatalogueOutcome Outcome, IReadOnlyList<CatalogueHit> Hits, DateTimeOffset? RetryAfter = null, string? Problem = null);

/// <summary>What a catalogue answered</summary>
public enum CatalogueOutcome
{
    /// <summary>It knows the ISBN</summary>
    Found,

    /// <summary>It does not know the ISBN</summary>
    NotFound,

    /// <summary>It could not be asked (network, timeout, an error status, an answer that cannot be read)</summary>
    Failed,

    /// <summary>It asked us to slow down (429, 503 with Retry-After): further requests wait until <see cref="CatalogueAnswer.RetryAfter"/></summary>
    RateLimited,
}

/// <param name="Problem">Why it failed, for the catalogue's health (a status code, a time-out, "unreadable answer: ...")</param>
/// <param name="Unreadable">The answer came but could not be read: the catalogue's format may have changed</param>
public sealed record CatalogueAnswer(CatalogueOutcome Outcome, BookRecord? Record = null, DateTimeOffset? RetryAfter = null, string? Problem = null, bool Unreadable = false);

/// <summary>How a catalogue has answered since the server started (the Server page's "Online catalogues", docs/isbn-lookup.md)</summary>
public sealed record CatalogueHealth(
    string Source,
    int Asked,
    int Found,
    int NotFound,
    int Failed,
    int Unreadable,
    int RateLimited,
    int ProblemsInARow,
    DateTimeOffset? LastAsked,
    DateTimeOffset? LastFound,
    DateTimeOffset? LastProblem,
    string? LastProblemReason,
    DateTimeOffset? BlockedUntil);
