namespace StripWolf.Server.Application.Persistence;

/// <summary>
/// Port: the runs that arranged the files of a library, series by series (tables <c>folder_arrangement</c>, <c>folder_arrangement_series</c>
/// and <c>folder_arrangement_file</c>; docs/folder-structure.md, "Arranging the files"), see the adapter <c>FolderArrangementRepository</c>
/// </summary>
public interface IFolderArrangementRepository
{
    /// <summary>The series of a library that are no one-shots, with their books whose files are there</summary>
    Task<List<ArrangeableSeries>> ListSeriesAsync(string libraryId, CancellationToken cancellationToken = default);

    /// <summary>Stores a run an admin approved, every series of it <see cref="SeriesMoveStates.Waiting"/>, and forgets the oldest runs of the library</summary>
    Task<long> CreateAsync(string libraryId, FolderTarget target, IReadOnlyList<SeriesMove> moves, CancellationToken cancellationToken = default);

    /// <summary>The runs of a library, newest first, with their series but without the files</summary>
    Task<List<ArrangementRun>> ListRunsAsync(string libraryId, CancellationToken cancellationToken = default);

    /// <summary>The series of a library's runs in one of these states with their files, in their order; of one run only with <paramref name="runId"/></summary>
    Task<List<SeriesMove>> ListMovesAsync(string libraryId, long? runId, IReadOnlyCollection<string> states, CancellationToken cancellationToken = default);

    /// <summary>Stores a series as it is given, its files included</summary>
    Task SaveAsync(SeriesMove move, CancellationToken cancellationToken = default);

    /// <summary>
    /// The files were moved: gives the books, and everything that knows them by their paths, the new ones. The series follows with
    /// <see cref="FollowedMove.SeriesId"/>, so it keeps its id, details, covers and lists. A book that had its writer from its author folder
    /// only keeps that name when it leaves the folder. Can be repeated.
    /// </summary>
    Task FollowAsync(FollowedMove move, CancellationToken cancellationToken = default);
}

/// <summary>A series with the paths the scanner knows it by</summary>
public sealed record ArrangeableSeries(string Id, string Url, string Title, IReadOnlyList<ArrangeableBook> Books);

/// <param name="Number">The number its file name gives</param>
/// <param name="Writers">With the person its author folder is named after when it has no writer of its own</param>
public sealed record ArrangeableBook(string Id, string Url, float? Number, IReadOnlyList<string> Writers);

/// <summary>A run with its series (<see cref="SeriesMove.Files"/> is empty)</summary>
public sealed record ArrangementRun(long Id, FolderTarget Target, DateTime CreatedDate, IReadOnlyList<SeriesMove> Series);

/// <summary>A series of a run; paths are relative to the library folder, '/' separated</summary>
/// <param name="Joined">Its books went into a series that lay in <paramref name="To"/> already</param>
/// <param name="MarkFrom">Its folder was marked as one series</param>
/// <param name="MarkTo">The new folder got that mark</param>
/// <param name="Problem">One of <see cref="FolderPlanProblems"/> when it, or a part of it, did not move</param>
public sealed record SeriesMove(long Id, string SeriesId, string Title, string From, string To, string State, IReadOnlyList<MovedFile> Files,
    bool Joined = false, bool MarkFrom = false, bool MarkTo = false, string? Problem = null, string? Detail = null);

/// <param name="BookId">Null for a file beside the books (<c>cover.jpg</c>)</param>
/// <param name="Loose">It lay outside the folder of its series</param>
public sealed record MovedFile(string Source, string Target, string? BookId, bool Loose = false);

/// <summary>What <see cref="IFolderArrangementRepository.FollowAsync"/> records; full paths</summary>
/// <param name="SeriesId">The series whose folder moved as a whole; null when its books only go into, or come out of, another series</param>
/// <param name="Joins">Files that are in this series although they lie elsewhere from now on; with false, whose file came into its folder</param>
/// <param name="Author">The person the new author folder is named after, null without one</param>
public sealed record FollowedMove(string LibraryId, string Root, string? SeriesId, string From, string To, bool Joins, string? Author,
    IReadOnlyList<MovedFile> Files);

/// <summary>The states of a <see cref="SeriesMove"/></summary>
public static class SeriesMoveStates
{
    public const string Waiting = "WAITING";

    /// <summary>Its files are on their way (or the server was killed then: the next scan finishes it)</summary>
    public const string Moving = "MOVING";

    public const string Moved = "MOVED";

    /// <summary>It stays where it was; <see cref="SeriesMove.Problem"/> says why</summary>
    public const string Left = "LEFT";

    public const string Undoing = "UNDOING";

    public const string Undone = "UNDONE";
}
