

namespace StripWolf.Server.Application.Persistence;

/// <summary>What a <see cref="FeedChange"/> is about</summary>
public enum ChangeFeedKind
{
    Series,
    Book,

    /// <summary>A user's read progress of a book (<see cref="FeedChange.EntityId"/> is the book)</summary>
    ReadProgress,

    /// <summary>A user's read progress of a series changed (a series row of the change log with a user)</summary>
    ReadProgressSeries,
    ReadList,
    Collection,

    /// <summary>A user's access changed (<see cref="FeedChange.EntityId"/> is the user)</summary>
    Access,
}


/// <summary>A member of a collection (a series) or read list (a book) with its library, for filtering by access</summary>
public readonly record struct FeedMember(string Id, string LibraryId);


/// <summary>
/// One entity that changed, coalesced over the rows of the change log that were read. <see cref="Deleted"/>: the entity is gone,
/// soft-deleted or (read progress) removed. <see cref="Added"/>: it was created after the previous batch.
/// </summary>
public sealed record FeedChange(ChangeFeedKind Kind, string EntityId, string? UserId, bool Deleted, bool Added, string? LibraryId, string? SeriesId)
{
    /// <summary>The series of a collection or the books of a read list (empty for every other kind and for deleted ones)</summary>
    public IReadOnlyList<FeedMember> Members { get; init; } = [];
}


/// <summary>The changes after a cursor and the cursor to continue from</summary>
public sealed record ChangeFeedBatch(IReadOnlyList<FeedChange> Changes, long Cursor, bool HasMore);
