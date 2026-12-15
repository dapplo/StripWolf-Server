namespace StripWolf.Server.Domain;

/// <summary>
/// A shelf (StripWolf, no Komga counterpart): a named rule over series labels (Komga's sharing labels), genres and tags. A series is
/// on the shelf when it has at least one of the wanted labels, genres or tags (<see cref="LabelsAny"/>, <see cref="GenresAny"/>,
/// <see cref="TagsAny"/>), none of the left-out ones (<see cref="LabelsNone"/>, <see cref="GenresNone"/>, <see cref="TagsNone"/>:
/// leaving out always wins), and (when <see cref="LibraryIds"/> is not empty) lies in one of those libraries. Tags are the series'
/// own and its books' tags, as Komga's tag filter. A user given shelves sees only the series of those shelves.
/// </summary>
public sealed record Shelf
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>A series with one of these labels is on the shelf (lower case); picking a series by hand adds one of them</summary>
    public IReadOnlyList<string> LabelsAny { get; init; } = [];
    /// <summary>A series with one of these labels is never on the shelf (lower case)</summary>
    public IReadOnlyList<string> LabelsNone { get; init; } = [];
    /// <summary>A series with one of these genres is on the shelf (lower case)</summary>
    public IReadOnlyList<string> GenresAny { get; init; } = [];
    /// <summary>A series with one of these genres is never on the shelf (lower case)</summary>
    public IReadOnlyList<string> GenresNone { get; init; } = [];
    /// <summary>A series with one of these tags (its own or a book's) is on the shelf (lower case)</summary>
    public IReadOnlyList<string> TagsAny { get; init; } = [];
    /// <summary>A series with one of these tags (its own or a book's) is never on the shelf (lower case)</summary>
    public IReadOnlyList<string> TagsNone { get; init; } = [];
    /// <summary>Empty: every library</summary>
    public IReadOnlyList<string> LibraryIds { get; init; } = [];
    /// <summary>The users that see only their shelves and have this one</summary>
    public IReadOnlyList<string> UserIds { get; init; } = [];
    public DateTime CreatedDate { get; init; }
    public DateTime LastModifiedDate { get; init; }

    /// <summary>Whether series can be put on it by hand (it has a wanted label to give them)</summary>
    public bool CanPick => LabelsAny.Count > 0;

    /// <summary>Whether a series with these labels, genres and tags (its own and its books') in this library is on the shelf</summary>
    public bool Holds(IReadOnlyCollection<string> labels, IReadOnlyCollection<string> genres, IReadOnlyCollection<string> tags, string libraryId) =>
        (Any(LabelsAny, labels) || Any(GenresAny, genres) || Any(TagsAny, tags))
        && !Any(LabelsNone, labels) && !Any(GenresNone, genres) && !Any(TagsNone, tags)
        && (LibraryIds.Count == 0 || LibraryIds.Contains(libraryId, StringComparer.Ordinal));

    /// <summary>A stable text form of the rule (for access fingerprints; never parsed)</summary>
    public string RuleText() =>
        string.Join('|', Id, string.Join(',', LabelsAny), string.Join(',', LabelsNone), string.Join(',', GenresAny), string.Join(',', GenresNone),
            string.Join(',', TagsAny), string.Join(',', TagsNone), string.Join(',', LibraryIds));

    internal static bool Any(IReadOnlyList<string> rule, IReadOnlyCollection<string> values) =>
        rule.Any(value => values.Contains(value, StringComparer.OrdinalIgnoreCase));
}

/// <summary>Body of <c>POST /api/stripwolf/v1/shelves</c></summary>
public sealed record ShelfCreation
{
    public string Name { get; init; } = "";
    public IReadOnlyList<string> LabelsAny { get; init; } = [];
    public IReadOnlyList<string> LabelsNone { get; init; } = [];
    public IReadOnlyList<string> GenresAny { get; init; } = [];
    public IReadOnlyList<string> GenresNone { get; init; } = [];
    public IReadOnlyList<string> TagsAny { get; init; } = [];
    public IReadOnlyList<string> TagsNone { get; init; } = [];
    public IReadOnlyList<string> LibraryIds { get; init; } = [];
}

/// <summary>Body of <c>PATCH /api/stripwolf/v1/shelves/{id}</c>: null fields are kept</summary>
public sealed record ShelfUpdate(string? Name, IReadOnlyList<string>? LabelsAny, IReadOnlyList<string>? LabelsNone, IReadOnlyList<string>? LibraryIds,
    IReadOnlyList<string>? GenresAny = null, IReadOnlyList<string>? GenresNone = null, IReadOnlyList<string>? TagsAny = null, IReadOnlyList<string>? TagsNone = null)
{
    /// <summary>Whether the update changes which series are on the shelf</summary>
    public bool ChangesRule => LabelsAny is not null || LabelsNone is not null || GenresAny is not null || GenresNone is not null
        || TagsAny is not null || TagsNone is not null || LibraryIds is not null;
}

/// <summary>Validation and normalization of shelf input (values lower case and trimmed, like Komga's sharing labels, genres and tags)</summary>
public static class ShelfRules
{
    public const int MaxName = 255;
    public const int MaxLabel = 100;

    /// <summary>Labels (or genres, tags) trimmed, lower case, without blanks and duplicates, in their first order</summary>
    public static IReadOnlyList<string> Labels(IEnumerable<string>? labels) =>
        (labels ?? []).Select(label => label.Trim().ToLowerInvariant()).Where(label => label.Length > 0).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>The problem with a shelf as it would be stored (values already normalized by <see cref="Labels"/>), null when it is fine</summary>
    public static string? Problem(string name, Shelf rule)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > MaxName)
        {
            return $"The name must have 1 to {MaxName} characters";
        }
        if (rule.LabelsAny.Count == 0 && rule.GenresAny.Count == 0 && rule.TagsAny.Count == 0)
        {
            return "A shelf needs at least one label, genre or tag to show";
        }
        var all = rule.LabelsAny.Concat(rule.LabelsNone).Concat(rule.GenresAny).Concat(rule.GenresNone).Concat(rule.TagsAny).Concat(rule.TagsNone);
        if (all.Any(value => value.Length > MaxLabel))
        {
            return $"A label, genre or tag has at most {MaxLabel} characters";
        }
        if (rule.LabelsAny.Intersect(rule.LabelsNone, StringComparer.Ordinal).Any()
            || rule.GenresAny.Intersect(rule.GenresNone, StringComparer.Ordinal).Any()
            || rule.TagsAny.Intersect(rule.TagsNone, StringComparer.Ordinal).Any())
        {
            return "A label, genre or tag cannot be both shown and left out";
        }
        return null;
    }
}

/// <summary>
/// A labelled series that left the disk for good (its trash was emptied, its library removed or its last upload deleted): its title,
/// labels and the file hashes of its books are kept so that shelves can list it as "gone from disk", and so that a book with one of
/// those hashes brings the labels back to whatever series it lands in.
/// </summary>
public sealed record GoneSeries
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    /// <summary>The library it was in, by name (the library may be gone too)</summary>
    public string LibraryName { get; init; } = "";
    public IReadOnlyList<string> Labels { get; init; } = [];
    /// <summary>How many of its books had a file hash (0: it cannot come back by itself)</summary>
    public int BookCount { get; init; }
    public DateTime GoneDate { get; init; }

    /// <summary>
    /// Whether it would be on the shelf now by its labels (only labels are kept: a shelf of only genres or tags has no gone series; the
    /// shelf's library limit is ignored, the library may be gone)
    /// </summary>
    public bool WasOn(Shelf shelf) => Shelf.Any(shelf.LabelsAny, Labels) && !Shelf.Any(shelf.LabelsNone, Labels);
}
