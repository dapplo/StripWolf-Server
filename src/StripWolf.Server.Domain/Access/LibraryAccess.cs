namespace StripWolf.Server.Domain;

/// <summary>
/// What a caller may see: all libraries or an explicit set, plus Komga's content restrictions (age rating and sharing
/// labels). Every repository query takes one and enforces it in SQL, so an id from another library is simply not found.
/// Build it with <see cref="Repositories.UserRepository.GetAccessAsync"/> (or <see cref="All"/>/<see cref="Only"/>).
/// </summary>
public sealed record LibraryAccess
{
    /// <summary>Builds the access of a user (shared libraries and content restrictions)</summary>
    public static LibraryAccess Of(User user)
    {
        var restrictions = new ContentRestrictions(
            user.AgeRestriction?.Age,
            user.AgeRestriction?.Restriction == "ALLOW_ONLY",
            user.LabelsAllow,
            user.LabelsExclude,
            user.Shelves);
        if (user.SharedAllLibraries)
        {
            return restrictions.IsRestricted ? LibraryAccess.AllRestricted(restrictions) : LibraryAccess.All;
        }
        return LibraryAccess.Only(user.SharedLibrariesIds, restrictions);
    }

    private LibraryAccess(IReadOnlySet<string>? libraryIds, ContentRestrictions restrictions)
    {
        LibraryIds = libraryIds;
        Restrictions = restrictions;
    }

    /// <summary>Everything in the catalogue (admins); ignored files (<c>book.ignored_reason</c>) stay out, as for every user</summary>
    public static LibraryAccess All { get; } = new(null, ContentRestrictions.None);

    /// <summary>
    /// Everything, ignored files included: background work on files (analysis, hashing, conversion) and an admin opening an ignored
    /// file by id. Never for lists.
    /// </summary>
    public static LibraryAccess System { get; } = new(null, ContentRestrictions.None) { IncludeIgnored = true };

    /// <summary>
    /// True: ignored files (books with an <c>ignored_reason</c>, series of only such books) are visible too. False for every list and
    /// for non-admins, so an ignored file behaves like a missing one.
    /// </summary>
    public bool IncludeIgnored { get; private init; }

    /// <summary>This access with ignored files visible (an admin opening one by id)</summary>
    public LibraryAccess WithIgnored() => IncludeIgnored ? this : new LibraryAccess(LibraryIds, Restrictions) { IncludeIgnored = true, WithinShelves = WithinShelves };

    /// <summary>
    /// StripWolf: shelves the caller narrowed a request to (e.g. <c>shelf_id</c> on the collection and read list lists); a series must be on
    /// every one of them, on top of everything else this access allows. Unlike <see cref="ContentRestrictions.Shelves"/> this is a filter
    /// the caller chose, never a permission.
    /// </summary>
    public IReadOnlyList<Shelf> WithinShelves { get; private init; } = [];

    /// <summary>This access narrowed to the series on <paramref name="shelf"/> (by its rule)</summary>
    public LibraryAccess Within(Shelf shelf) =>
        new LibraryAccess(LibraryIds, Restrictions) { IncludeIgnored = IncludeIgnored, WithinShelves = [.. WithinShelves, shelf] };

    /// <summary>Only these libraries (an empty set sees nothing)</summary>
    public static LibraryAccess Only(IEnumerable<string> libraryIds, ContentRestrictions? restrictions = null)
    {
        return new LibraryAccess(new HashSet<string>(libraryIds, StringComparer.Ordinal), restrictions ?? ContentRestrictions.None);
    }

    /// <summary>All libraries but with content restrictions</summary>
    public static LibraryAccess AllRestricted(ContentRestrictions restrictions) => new(null, restrictions);

    /// <summary>null: all libraries</summary>
    public IReadOnlySet<string>? LibraryIds { get; }

    public ContentRestrictions Restrictions { get; }

    /// <summary>true when there is no restriction at all</summary>
    public bool IsUnrestricted => LibraryIds is null && !Restrictions.IsRestricted && WithinShelves.Count == 0;

    /// <summary>Whether the library itself is visible (content restrictions apply to series, not libraries)</summary>
    public bool CanSeeLibrary(string libraryId) => LibraryIds is null || LibraryIds.Contains(libraryId);

    /// <summary>A stable text form of this access (for cache keys and ETags; never parsed)</summary>
    public string Fingerprint()
    {
        var libraries = LibraryIds is null ? "*" : string.Join(',', LibraryIds.Order(StringComparer.Ordinal));
        var r = Restrictions;
        return string.Create(global::System.Globalization.CultureInfo.InvariantCulture,
            $"{(IncludeIgnored ? "+" : "")}{libraries}|{r.AgeRestriction}|{r.AgeAllowOnly}|{string.Join(',', r.LabelsAllow.Order(StringComparer.Ordinal))}|{string.Join(',', r.LabelsExclude.Order(StringComparer.Ordinal))}|{string.Join(';', r.Shelves.Select(shelf => shelf.RuleText()).Order(StringComparer.Ordinal))}|{string.Join(';', WithinShelves.Select(shelf => shelf.RuleText()).Order(StringComparer.Ordinal))}");
    }

    /// <summary>The intersection of this access with a library filter (e.g. <c>library_id</c> query parameters)</summary>
    public LibraryAccess Narrow(IReadOnlyCollection<string>? libraryIds)
    {
        if (libraryIds is null || libraryIds.Count == 0)
        {
            return this;
        }
        var set = new HashSet<string>(libraryIds, StringComparer.Ordinal);
        if (LibraryIds is not null)
        {
            set.IntersectWith(LibraryIds);
        }
        return new LibraryAccess(set, Restrictions) { IncludeIgnored = IncludeIgnored, WithinShelves = WithinShelves };
    }
}

/// <summary>Komga's per-user content restrictions</summary>
/// <param name="AgeRestriction">Age limit, null for none</param>
/// <param name="AgeAllowOnly">true: ALLOW_ONLY (only series rated at most the age); false: EXCLUDE (hide series rated the age or more)</param>
/// <param name="LabelsAllow">Only series with one of these sharing labels (empty: no such rule)</param>
/// <param name="LabelsExclude">Hide series with one of these sharing labels</param>
/// <param name="ShelfRules">
/// StripWolf: only series on one of these shelves (by that shelf's own labels, genres, tags and libraries); when set, it replaces
/// <paramref name="LabelsAllow"/> and <paramref name="LabelsExclude"/> (derived from the shelves for Komga clients). Null or empty: no such rule.
/// </param>
public sealed record ContentRestrictions(int? AgeRestriction, bool AgeAllowOnly, IReadOnlyList<string> LabelsAllow, IReadOnlyList<string> LabelsExclude,
    IReadOnlyList<Shelf>? ShelfRules = null)
{
    public static ContentRestrictions None { get; } = new(null, false, [], []);

    /// <summary>The shelves the caller is limited to (empty: none)</summary>
    public IReadOnlyList<Shelf> Shelves => ShelfRules ?? [];

    public bool IsRestricted => AgeRestriction is not null || LabelsAllow.Count > 0 || LabelsExclude.Count > 0 || Shelves.Count > 0;
}
