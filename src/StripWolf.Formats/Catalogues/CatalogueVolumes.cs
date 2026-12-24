namespace StripWolf.Formats.Catalogues;

/// <summary>
/// A volume of a catalogue that numbers single issues (a Metron series, docs/isbn-lookup.md "Find in catalogue"): several share a
/// name ("Batman (2011)", "Batman (2016)"), told apart by the year they began
/// </summary>
/// <param name="Source">The catalogue (<see cref="LookupSources.Metron"/> or <see cref="LookupSources.Gcd"/>)</param>
/// <param name="Id">The catalogue's own id of the volume</param>
/// <param name="Name">Its name without the year ("Batman")</param>
/// <param name="YearBegan">The year its first issue came out, or null</param>
/// <param name="YearEnd">The year its last issue came out, or null (running, or not known)</param>
/// <param name="IssueCount">How many issues the catalogue knows of it</param>
/// <param name="Publisher">Its publisher, or null</param>
/// <param name="Type">What it is as the catalogue says it ("Single Issue", "Limited Series", "Trade Paperback", "One-Shot"), or null</param>
public sealed record CatalogueVolume(string Source, string Id, string Name, int? YearBegan, int? YearEnd, int IssueCount, string? Publisher, string? Type)
{
    /// <summary>How its issues are bound, as the catalogue says it ("Softcover", "harde kaft"): editions of one series differ only in this; or null</summary>
    public string? Binding { get; init; }

    /// <summary>Its language (ISO 639-1), or null when the catalogue does not say</summary>
    public string? Language { get; init; }
}

/// <summary>Which volumes a search is for</summary>
/// <param name="Languages">Their languages (ISO 639-1); empty: any</param>
/// <param name="YearBegan">The year they began, null: any; when the catalogue has none of that year, those of every year are found</param>
public sealed record CatalogueVolumeFilter(IReadOnlyList<string> Languages, int? YearBegan = null)
{
    /// <summary>Every volume</summary>
    public static CatalogueVolumeFilter None { get; } = new([]);
}

/// <summary>An issue of a <see cref="CatalogueVolume"/>, as its issue list gives it (no title, credits or summary: one request each)</summary>
/// <param name="Id">The catalogue's own id of the issue (its details: <c>IBookCatalogues.RecordAsync</c>)</param>
/// <param name="Number">Its number as written ("1", "½", "1.MU")</param>
/// <param name="CoverDate">The date printed on its cover, else its store date, or null</param>
/// <param name="ImageUrl">Its cover image (https), or null</param>
public sealed record CatalogueIssue(string Id, string Number, DateOnly? CoverDate, string? ImageUrl);
