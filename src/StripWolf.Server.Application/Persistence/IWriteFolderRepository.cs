namespace StripWolf.Server.Application.Persistence;

/// <summary>
/// Port: the books in a library's write folder, and the moves of their files into the library's root that are under way (table
/// <c>write_folder_move</c>; docs/architecture.md, "Moving books into the root"), see the adapter <c>WriteFolderRepository</c>
/// </summary>
public interface IWriteFolderRepository
{
    /// <summary>The books of a library whose file lies under <paramref name="folder"/> and is not known to be gone, by path</summary>
    Task<List<WriteFolderBook>> ListBooksAsync(string libraryId, string folder, CancellationToken cancellationToken = default);

    /// <summary>The moves that were started and not finished</summary>
    Task<List<WriteFolderMove>> ListMovesAsync(string libraryId, CancellationToken cancellationToken = default);

    /// <summary>Notes a move before the first byte is written, so a server that is killed can finish it</summary>
    Task StartMoveAsync(string libraryId, WriteFolderMove move, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gives everything that knows the file by its path the new one, except the book itself (the scanner moves it): the series a person
    /// put it in, the admin's decision to ignore or keep it, and the import that placed it (for its undo)
    /// </summary>
    Task FollowMoveAsync(string libraryId, WriteFolderMove move, CancellationToken cancellationToken = default);

    /// <summary>Forgets a move: it is finished, or given up</summary>
    Task EndMoveAsync(string libraryId, WriteFolderMove move, CancellationToken cancellationToken = default);
}

/// <summary>A book in a write folder, with its file as the last scan saw it</summary>
public sealed record WriteFolderBook(string BookId, string Url, long FileSize, DateTime FileLastModified);

/// <summary>A book file on its way from the write folder to the root</summary>
public sealed record WriteFolderMove(string Source, string Target);
