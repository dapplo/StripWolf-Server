namespace StripWolf.Server.Application.Persistence;

/// <summary>Results of a catalogue (<c>isbn_lookup.result</c>) and of a book's lookup (<c>book_isbn_lookup.result</c>)</summary>
public static class IsbnLookupResults
{
    /// <summary>Catalogue: it knows the ISBN (the record is stored)</summary>
    public const string Found = "FOUND";

    /// <summary>Book: a catalogue knew the ISBN; the empty fields it could fill are filled</summary>
    public const string Applied = "APPLIED";

    /// <summary>Catalogue or book: no catalogue knows the ISBN</summary>
    public const string None = "NONE";

    /// <summary>Catalogue or book: a catalogue could not be asked (network, an error answer, a rate limit); retried later</summary>
    public const string Failed = "FAILED";

    /// <summary>
    /// Book: some catalogues answered and what they knew was filled, but another could not be asked (a rate limit, the network); retried
    /// like <see cref="Failed"/>, and the retry fills what is still empty
    /// </summary>
    public const string Partial = "PARTIAL";
}


/// <summary>
/// Names of the fields a lookup filled (<c>book_isbn_lookup.fields</c>, comma separated, each with the catalogue it came from:
/// <c>title:DNB,summary:GOOGLEBOOKS,links:DNB+GOOGLEBOOKS</c>)
/// </summary>
public static class IsbnLookupFields
{
    public const string Title = "title";
    public const string Summary = "summary";
    public const string Number = "number";
    public const string ReleaseDate = "releaseDate";
    public const string Authors = "authors";
    public const string Links = "links";
    public const string Publisher = "publisher";
    public const string SeriesPublisher = "seriesPublisher";
    public const string SeriesLanguage = "seriesLanguage";

    /// <summary>A collected edition's ISBN, from a match to a catalogue's issue (docs/isbn-lookup.md, "Find in catalogue")</summary>
    public const string Isbn = "isbn";
}


/// <summary>A field a lookup filled and the catalogues it came from (empty for lookups recorded before sources were kept)</summary>
public sealed record FilledField(string Field, IReadOnlyList<string> Sources);


/// <summary>A book's last lookup (<c>book_isbn_lookup</c>)</summary>
public sealed record BookLookupRecord(string Isbn, string Result, DateTime LookedUp, IReadOnlyList<FilledField> Fields);


/// <summary>A cached answer of one catalogue for one ISBN</summary>
public sealed record CachedLookup(string Result, string? Record, DateTime LookedUp);


/// <summary>What the catalogues say about a book's ISBN (merged), to be filled into its empty fields</summary>
public sealed record IsbnMetadataInput
{
    public string? Title { get; init; }
    public string? Series { get; init; }
    public string? Number { get; init; }
    public string? Publisher { get; init; }
    public DateOnly? ReleaseDate { get; init; }
    public string? Summary { get; init; }
    public string? Language { get; init; }
    public IReadOnlyList<Author> Authors { get; init; } = [];

    /// <summary>The catalogue each value came from, by field name (<see cref="IsbnLookupFields"/>), recorded with the filled fields</summary>
    public IReadOnlyDictionary<string, string> FieldSources { get; init; } = new Dictionary<string, string>();
    public IReadOnlyList<WebLink> Links { get; init; } = [];
}
