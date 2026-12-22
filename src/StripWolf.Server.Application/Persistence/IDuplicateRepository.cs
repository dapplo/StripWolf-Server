namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>DuplicateRepository</c></summary>
public interface IDuplicateRepository
{
    /// <summary>
    /// One page of groups, ordered by reason (identical files first) and the series title of their first book. <paramref name="libraryId"/>
    /// keeps the groups with a book in that library (the group still lists its books in other visible libraries);
    /// <paramref name="reason"/> one of <see cref="DuplicateReasons"/>; <paramref name="decided"/> true keeps the groups with a kept
    /// copy, false the undecided ones. Read state is <paramref name="userId"/>'s.
    /// </summary>
    Task<ResultPage<DuplicateGroup>> ListAsync(LibraryAccess access, string userId, PageRequest page, string? libraryId = null, string? reason = null, bool? decided = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Keeps <paramref name="bookId"/> of the group (<paramref name="reason"/>, <paramref name="key"/>), replacing an earlier choice.
    /// False when there is no such group the caller sees or the book is not one of its books.
    /// </summary>
    Task<bool> ChooseAsync(LibraryAccess access, string reason, string key, string bookId, string userId, CancellationToken cancellationToken = default);

    /// <summary>Forgets the kept copy of a group (it is undecided again); false when there was no choice</summary>
    Task<bool> ClearAsync(string reason, string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// The copies to clean up: every book of a decided group (as the caller sees it) that is not the kept copy, and not the kept copy
    /// of another decided group either (a book kept in its FILE group is never listed because its ISBN group kept another file).
    /// Each book once, ordered by library and path. <paramref name="libraryId"/> keeps the copies in that library.
    /// </summary>
    Task<List<DuplicateCleanupRow>> CleanupAsync(LibraryAccess access, string? libraryId = null, CancellationToken cancellationToken = default);

    /// <summary>Groups per library the caller sees (a group with books in two libraries counts for both); libraries without groups are left out</summary>
    Task<Dictionary<string, int>> CountByLibraryAsync(LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>
    /// The groups without a kept copy, as <see cref="ListAsync"/> with <c>decided</c> false: in all, and per library (a group with books
    /// in two libraries counts for both, so the libraries can add up to more than all)
    /// </summary>
    Task<LibraryTally> CountUndecidedAsync(LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>
    /// The books the caller sees that an upload would duplicate (<c>POST /api/stripwolf/v1/uploads/check</c>): the same file hash
    /// (<see cref="DuplicateReasons.File"/>), the same ISBN-13 (<see cref="DuplicateReasons.Isbn"/>) or the same other barcode number
    /// (<see cref="DuplicateReasons.Gtin"/>, a <c>Gtin.DuplicateKey</c>). Books in the trash and originals hidden by a replacement
    /// are left out. A book can be listed once per reason; at most <paramref name="limit"/> rows, by index lookups only.
    /// </summary>
    Task<List<DuplicateMatch>> MatchesAsync(LibraryAccess access, string? fileHash, string? isbn, string? gtin, int limit, CancellationToken cancellationToken = default);
}
