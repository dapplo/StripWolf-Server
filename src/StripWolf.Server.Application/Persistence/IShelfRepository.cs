namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>ShelfRepository</c></summary>
public interface IShelfRepository
{
    /// <summary>All shelves sorted by name</summary>
    Task<List<Shelf>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>One shelf, null when unknown</summary>
    Task<Shelf?> GetAsync(string shelfId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a shelf (labels already normalized by <see cref="ShelfRules"/>); throws <see cref="DataConflictException"/> when the
    /// name exists (case-insensitive). Unknown library ids are ignored.
    /// </summary>
    Task<Shelf> CreateAsync(ShelfCreation creation, CancellationToken cancellationToken = default);

    /// <summary>
    /// Applies a PATCH (null fields kept). Returns the users whose access changed (those given this shelf; their labels are derived
    /// again in the same transaction), null when the shelf is unknown.
    /// </summary>
    Task<List<string>?> UpdateAsync(string shelfId, ShelfUpdate update, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a shelf; false when unknown. Throws <see cref="DataConflictException"/> while users are given it: taking it away
    /// could otherwise show them everything.
    /// </summary>
    Task<bool> DeleteAsync(string shelfId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Puts series on a shelf by adding <paramref name="label"/> (one of the shelf's <c>LabelsAny</c>; null: the first) to each. Returns
    /// the number of series that changed, null when the shelf is unknown. Unknown series ids are ignored.
    /// </summary>
    Task<int?> AddSeriesAsync(string shelfId, IReadOnlyCollection<string> seriesIds, string? label, CancellationToken cancellationToken = default);

    /// <summary>Takes series off a shelf by removing every one of its <c>LabelsAny</c> from them; the number changed, null when the shelf is unknown</summary>
    Task<int?> RemoveSeriesAsync(string shelfId, IReadOnlyCollection<string> seriesIds, CancellationToken cancellationToken = default);

    /// <summary>The shelves a series is on (by its labels and library), sorted by name; empty when the series is unknown</summary>
    Task<List<Shelf>> ListForSeriesAsync(string seriesId, CancellationToken cancellationToken = default);

    /// <summary>The shelves a user sees only (empty: everything)</summary>
    Task<List<string>> ListForUserAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gives a user only these shelves (empty: everything again) and derives their <c>labelsAllow</c> and <c>labelsExclude</c> from
    /// them (cleared when a user limited to shelves gets everything again; an empty list for a user without shelves changes nothing,
    /// so labels set through the Komga API stay). False when the user is unknown; throws <see cref="ArgumentException"/> for an unknown shelf
    /// id (a typo must never mean "everything").
    /// </summary>
    Task<bool> SetForUserAsync(string userId, IReadOnlyCollection<string> shelfIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// The "gone from disk" records that were on this shelf (labelled series deleted for good), newest first; null when the shelf
    /// is unknown
    /// </summary>
    Task<List<GoneSeries>?> ListGoneAsync(string shelfId, CancellationToken cancellationToken = default);

    /// <summary>Forgets a "gone from disk" record (its labels will not come back); false when unknown</summary>
    Task<bool> DismissGoneAsync(string goneId, CancellationToken cancellationToken = default);
}
