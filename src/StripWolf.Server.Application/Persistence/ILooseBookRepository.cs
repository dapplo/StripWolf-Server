namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>LooseBookRepository</c> (docs/loose-books.md)</summary>
public interface ILooseBookRepository
{
    /// <summary>The joins of a library: book path to series url</summary>
    Task<Dictionary<string, string>> JoinsAsync(string libraryId, CancellationToken cancellationToken = default);

    /// <summary>The joins of a library with their books and series as far as the database knows them, newest first</summary>
    Task<List<LooseBookJoin>> ListJoinsAsync(string libraryId, CancellationToken cancellationToken = default);

    /// <summary>The loose books of a library: books of one-shot series that are not deleted, ignored or superseded, by name</summary>
    Task<List<LooseBook>> ListLooseAsync(string libraryId, CancellationToken cancellationToken = default);

    /// <summary>How many books <see cref="ListLooseAsync"/> lists, per library (only libraries with loose books)</summary>
    Task<Dictionary<string, int>> CountLooseAsync(CancellationToken cancellationToken = default);

    /// <summary>A book of a series of the library (not a one-shot, not deleted) with this file hash, else with this ISBN; null when none</summary>
    Task<LooseBookTwin?> FindTwinAsync(string libraryId, string bookId, string hash, string isbn, CancellationToken cancellationToken = default);

    /// <summary>Puts a book file in a series, by the url of its folder (replaces an earlier join of the file)</summary>
    Task AddJoinAsync(string libraryId, string bookUrl, string seriesUrl, string? userId, CancellationToken cancellationToken = default);

    /// <summary>Gives a join the new paths of its file and series folder after a rename on the disk (replaces a join of the new path)</summary>
    Task RenameJoinAsync(string libraryId, string bookUrl, string newBookUrl, string newSeriesUrl, CancellationToken cancellationToken = default);

    /// <summary>Removes the join of a book file; false when it had none</summary>
    Task<bool> RemoveJoinAsync(string libraryId, string bookUrl, CancellationToken cancellationToken = default);
}
