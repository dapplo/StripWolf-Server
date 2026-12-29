namespace StripWolf.Server.Domain;

/// <summary>What a user marked a book or series as, for themselves (docs/stripwolf-api.md, "Want to read and set aside")</summary>
public enum ReadingMarkKind
{
    /// <summary>A book or series they still want to read; the mark ends when it is read</summary>
    WantToRead,

    /// <summary>A series that stays out of "Keep reading" and "Up next"; the mark ends when they read in it again</summary>
    SetAside,
}

/// <summary>A mark a user has now</summary>
/// <param name="SeriesId">The marked series, null for a book</param>
/// <param name="BookId">The marked book, null for a series</param>
/// <param name="Date">When it was set</param>
public sealed record ReadingMark(ReadingMarkKind Kind, string? SeriesId, string? BookId, DateTime Date);

/// <summary>An entry of the user's "want to read" list: a book or a series</summary>
public sealed record WantToReadEntry(Book? Book, Series? Series, DateTime Added);

/// <summary>A time a user read in a book (docs/stripwolf-api.md, "Reading history")</summary>
/// <param name="Started">When the first page of that time was saved</param>
/// <param name="Ended">When the last one was</param>
/// <param name="FromPage">The page it began at (1-based)</param>
/// <param name="ToPage">The page it ended at</param>
/// <param name="Completed">The book was read to its end</param>
public sealed record ReadingHistoryEntry(string Id, Book Book, DateTime Started, DateTime Ended, int FromPage, int ToPage, bool Completed);
