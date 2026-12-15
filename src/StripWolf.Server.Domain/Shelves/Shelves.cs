namespace StripWolf.Server.Domain;

/// <summary>
/// A shelf (StripWolf, no Komga counterpart): a named rule over series labels (Komga's sharing labels). A series is on the shelf
/// when it has at least one of <see cref="LabelsAny"/>, none of <see cref="LabelsNone"/>, and (when <see cref="LibraryIds"/> is
/// not empty) lies in one of those libraries. A user given shelves sees only their series (their Komga <c>labelsAllow</c> and
/// <c>labelsExclude</c> are derived from the shelves; the library limit is for browsing only, Komga cannot express it per label).
/// </summary>
public sealed record Shelf
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>At least one: a series needs one of these labels (lower case)</summary>
    public IReadOnlyList<string> LabelsAny { get; init; } = [];
    /// <summary>A series with one of these labels is never on the shelf (lower case)</summary>
    public IReadOnlyList<string> LabelsNone { get; init; } = [];
    /// <summary>Empty: every library</summary>
    public IReadOnlyList<string> LibraryIds { get; init; } = [];
    /// <summary>The users that see only their shelves and have this one</summary>
    public IReadOnlyList<string> UserIds { get; init; } = [];
    public DateTime CreatedDate { get; init; }
    public DateTime LastModifiedDate { get; init; }

    /// <summary>Whether a series with these labels in this library is on the shelf</summary>
    public bool Holds(IReadOnlyCollection<string> labels, string libraryId) =>
        LabelsAny.Any(label => labels.Contains(label, StringComparer.OrdinalIgnoreCase))
        && !LabelsNone.Any(label => labels.Contains(label, StringComparer.OrdinalIgnoreCase))
        && (LibraryIds.Count == 0 || LibraryIds.Contains(libraryId, StringComparer.Ordinal));
}

/// <summary>Body of <c>POST /api/stripwolf/v1/shelves</c></summary>
public sealed record ShelfCreation
{
    public string Name { get; init; } = "";
    public IReadOnlyList<string> LabelsAny { get; init; } = [];
    public IReadOnlyList<string> LabelsNone { get; init; } = [];
    public IReadOnlyList<string> LibraryIds { get; init; } = [];
}

/// <summary>Body of <c>PATCH /api/stripwolf/v1/shelves/{id}</c>: null fields are kept</summary>
public sealed record ShelfUpdate(string? Name, IReadOnlyList<string>? LabelsAny, IReadOnlyList<string>? LabelsNone, IReadOnlyList<string>? LibraryIds);

/// <summary>Validation and normalization of shelf input (labels lower case and trimmed, like Komga's sharing labels)</summary>
public static class ShelfRules
{
    public const int MaxName = 255;
    public const int MaxLabel = 100;

    /// <summary>Labels trimmed, lower case, without blanks and duplicates, in their first order</summary>
    public static IReadOnlyList<string> Labels(IEnumerable<string>? labels) =>
        (labels ?? []).Select(label => label.Trim().ToLowerInvariant()).Where(label => label.Length > 0).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>The problem with a shelf as it would be stored, null when it is fine</summary>
    public static string? Problem(string name, IReadOnlyList<string> labelsAny, IReadOnlyList<string> labelsNone)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > MaxName)
        {
            return $"The name must have 1 to {MaxName} characters";
        }
        if (labelsAny.Count == 0)
        {
            return "A shelf needs at least one label";
        }
        if (labelsAny.Concat(labelsNone).Any(label => label.Length > MaxLabel))
        {
            return $"A label has at most {MaxLabel} characters";
        }
        if (labelsAny.Intersect(labelsNone, StringComparer.Ordinal).Any())
        {
            return "A label cannot be both wanted and left out";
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

    /// <summary>Whether it would be on the shelf now (the shelf's library limit is ignored: the library may be gone)</summary>
    public bool WasOn(Shelf shelf) =>
        shelf.LabelsAny.Any(label => Labels.Contains(label, StringComparer.OrdinalIgnoreCase))
        && !shelf.LabelsNone.Any(label => Labels.Contains(label, StringComparer.OrdinalIgnoreCase));
}
