using System.Security.Cryptography;
using System.Text;

namespace StripWolf.Server.Application.Libraries;

/// <summary>The moves a structure asks for, for an admin to approve</summary>
/// <param name="Token">Stands for exactly these moves: they are only started while the plan is still the same</param>
/// <param name="Moves">Also the series that have to stay (<see cref="PlannedMove.Problem"/>)</param>
public sealed record ArrangementPlan(FolderTarget Target, string Token, int SeriesCount, IReadOnlyList<PlannedMove> Moves);

/// <summary>The structure of a library, and the runs that arranged its files</summary>
/// <param name="Running">Files are being moved, or that waits</param>
/// <param name="UndoableRun">The run that can be undone: the newest one with something to move back</param>
public sealed record ArrangementOverview(Library Library, bool Running, long? UndoableRun, IReadOnlyList<ArrangementRun> Runs);

/// <summary>
/// Arranges the files of a writable library into a structure an admin chose (docs/folder-structure.md, "Arranging the files"): works out
/// the moves (<see cref="FolderPlanner"/>), moves what the admin approved, series by series, and moves it back when asked. Books and series
/// keep their ids. Every series is noted before its first file moves, so a killed server finishes it before the next scan.
/// </summary>
public sealed class FolderArrangement(
    IFolderArrangementRepository arrangements,
    ILibraryRepository libraries,
    IScanRepository scans,
    ILooseBookRepository looseBooks,
    IComicFiles comicFiles,
    ConversionQueue conversionQueue,
    SeriesScanner seriesScanner,
    ArchiveCache archives,
    TaskQueue queue,
    BackgroundPause pause,
    BackgroundThreads background,
    ScanProgressTracker progressTracker,
    ILogger<FolderArrangement> logger)
{
    /// <exception cref="ServiceException">The library is unknown.</exception>
    public async Task<ArrangementOverview> GetAsync(string libraryId, CancellationToken cancellationToken)
    {
        var library = await LibraryAsync(libraryId, cancellationToken);
        var runs = await arrangements.ListRunsAsync(libraryId, cancellationToken);
        return new ArrangementOverview(library, IsRunning(libraryId), runs.FirstOrDefault(CanUndo)?.Id, runs);
    }

    /// <summary>Stores the structure for new series; no file moves</summary>
    /// <exception cref="ServiceException">The library is unknown, or its folders are described otherwise (409).</exception>
    public async Task SaveTargetAsync(string libraryId, FolderTarget target, CancellationToken cancellationToken)
    {
        Check(await LibraryAsync(libraryId, cancellationToken), target);
        await libraries.UpdateAsync(libraryId, new LibraryUpdate { FolderTarget = target }, cancellationToken);
    }

    /// <exception cref="ServiceException">The library is unknown, not writable or unavailable, or its folders are described otherwise (409).</exception>
    public async Task<ArrangementPlan> PlanAsync(string libraryId, FolderTarget target, CancellationToken cancellationToken) =>
        await PlanAsync(await LibraryAsync(libraryId, cancellationToken), target, cancellationToken);

    private async Task<ArrangementPlan> PlanAsync(Library library, FolderTarget target, CancellationToken cancellationToken)
    {
        CheckWritable(library);
        Check(library, target);
        var stored = await arrangements.ListSeriesAsync(library.Id, cancellationToken);
        var joins = await looseBooks.JoinsAsync(library.Id, cancellationToken);
        return await background.Run(() =>
        {
            var folders = LibraryFolders.Of(library);
            var places = new BookPlaces(library, folders, joins);
            var series = stored.Select(one => new PlannedSeries(one.Id, folders.Relative(one.Url) ?? "", one.Title, one.Books.Select(book =>
                    new PlannedBook(book.Id, folders.InWrite(book.Url) ? null : folders.Relative(book.Url), places.FolderSeries(book.Url) != one.Url, book.Number, book.Writers)).ToList()))
                .Where(one => one.Folder.Length > 0).ToList();
            var moves = FolderPlanner.Plan(target, library.FolderRules, series, NamingRules.For(library.NamingLanguages));
            return new ArrangementPlan(target, Token(moves), series.Count, moves);
        }, cancellationToken);
    }

    /// <summary>Has the approved moves made, ahead of all background work, and stores the structure for new series</summary>
    /// <param name="token">The plan the admin saw (<see cref="ArrangementPlan.Token"/>)</param>
    /// <param name="leaveOut">The series of it that stay where they are</param>
    /// <exception cref="ServiceException">409: the plan is another one by now, nothing is left to move, or files are being moved already.</exception>
    public async Task StartAsync(string libraryId, FolderTarget target, string token, IReadOnlyCollection<string> leaveOut, CancellationToken cancellationToken)
    {
        var library = await LibraryAsync(libraryId, cancellationToken);
        CheckIdle(libraryId);
        var plan = await PlanAsync(library, target, cancellationToken);
        if (plan.Token != token)
        {
            throw new ServiceException(ServiceError.Conflict, "The library changed since the list was made; look at it again");
        }
        var left = leaveOut.ToHashSet(StringComparer.Ordinal);
        var moves = plan.Moves.Where(move => move.Problem is null && !left.Contains(move.SeriesId))
            .Select(move => new SeriesMove(0, move.SeriesId, move.Title, move.From, move.To, SeriesMoveStates.Waiting,
                move.Files.Select(file => new MovedFile(file.Source, file.Target, file.BookId, file.Loose)).ToList())).ToList();
        if (moves.Count == 0)
        {
            throw new ServiceException(ServiceError.Conflict, "There is nothing to move");
        }
        await libraries.UpdateAsync(libraryId, new LibraryUpdate { FolderTarget = target }, cancellationToken);
        var run = await arrangements.CreateAsync(libraryId, target, moves, cancellationToken);
        queue.Enqueue(new ArrangeFilesTask(libraryId, run));
    }

    /// <summary>Has everything a run moved go back; only the newest run that moved something, since a later one may have moved the same files</summary>
    /// <exception cref="ServiceException">409: another run has to be undone first, or files are being moved.</exception>
    public async Task UndoAsync(string libraryId, long runId, CancellationToken cancellationToken)
    {
        var overview = await GetAsync(libraryId, cancellationToken);
        CheckWritable(overview.Library);
        CheckIdle(libraryId);
        if (overview.UndoableRun != runId)
        {
            throw new ServiceException(ServiceError.Conflict, "Only the newest run that moved files can be undone");
        }
        queue.Enqueue(new ArrangeFilesTask(libraryId, runId, Undo: true));
    }

    /// <summary>
    /// A run or its undo (<see cref="ArrangeFilesTask"/>): series by series, so a stop leaves whole series. One that cannot be moved stays,
    /// with the reason. Waits while the background work is paused.
    /// </summary>
    public async Task RunAsync(ArrangeFilesTask task, CancellationToken cancellationToken)
    {
        if (await libraries.GetAsync(task.LibraryId, LibraryAccess.All, cancellationToken) is not { Writable: true } library || !Directory.Exists(library.Root))
        {
            return;
        }
        await FinishAsync(library, cancellationToken);
        var todo = await arrangements.ListMovesAsync(task.LibraryId, task.ArrangementId, [task.Undo ? SeriesMoveStates.Moved : SeriesMoveStates.Waiting], cancellationToken);
        if (todo.Count == 0)
        {
            return;
        }
        if (task.Undo)
        {
            todo.Reverse();
        }
        var progress = progressTracker.Find(library.Id);
        var own = progress is null;
        progress ??= progressTracker.Start(library.Id, ScanKinds.Maintenance, 1, ScanPhases.Analyzing);
        progress.MaintenanceStarted(MaintenanceTasks.ArrangeFiles, todo.Sum(Books));
        logger.LogInformation("Library {Library}: {Action} the files of {Count} series", library.Name, task.Undo ? "moving back" : "arranging", todo.Count);
        var moved = 0;
        try
        {
            foreach (var move in todo)
            {
                await pause.WaitAsync(cancellationToken);
                // the marks of its folders change with the series
                if (await libraries.GetAsync(library.Id, LibraryAccess.All, cancellationToken) is not { Writable: true } current)
                {
                    return;
                }
                if (await MoveAsync(current, move, task.Undo, cancellationToken))
                {
                    moved++;
                }
                for (var book = 0; book < Books(move); book++)
                {
                    progress.MaintenanceBookDone();
                }
            }
        }
        finally
        {
            progress.MaintenanceEnded();
            if (own)
            {
                progress.End(cancellationToken.IsCancellationRequested ? ScanPhases.Cancelled : ScanPhases.Done);
            }
            logger.LogInformation("Library {Library}: the files of {Moved} of {Count} series were moved", library.Name, moved, todo.Count);
        }

        static int Books(SeriesMove move) => move.Files.Count(file => file.BookId is not null);
    }

    /// <summary>
    /// Finishes the series a server was killed in the middle of. Runs before a library's files are compared with the database, which would
    /// take the half that moved for another series.
    /// </summary>
    public async Task FinishAsync(Library library, CancellationToken cancellationToken)
    {
        if (!library.Writable)
        {
            return;
        }
        foreach (var move in await arrangements.ListMovesAsync(library.Id, null, [SeriesMoveStates.Moving, SeriesMoveStates.Undoing], cancellationToken))
        {
            var current = await libraries.GetAsync(library.Id, LibraryAccess.All, cancellationToken) ?? library;
            await CarryOutAsync(current, move, move.State == SeriesMoveStates.Undoing);
        }
    }

    /// <summary>Checks a series and moves it; false when it stays (nothing was moved then)</summary>
    private async Task<bool> MoveAsync(Library library, SeriesMove move, bool undo, CancellationToken cancellationToken)
    {
        var folders = LibraryFolders.Of(library);
        var files = (undo ? move.Files.Select(Back) : move.Files).ToList();
        var (from, to) = undo ? (move.To, move.From) : (move.From, move.To);
        if (files.Any(file => file.BookId is { } id && conversionQueue.IsConverting(id)))
        {
            return await StayAsync(FolderPlanProblems.Busy);
        }
        var there = files.Where(file => File.Exists(Full(folders, file.Source))).ToList();
        if (!there.Any(file => file.BookId is not null))
        {
            return await StayAsync(FolderPlanProblems.Gone);
        }
        // a loose file or a cover whose name is taken stays; the books of a series go together or not at all
        if (there.FirstOrDefault(file => file is { BookId: not null, Loose: false } && Path.Exists(Full(folders, file.Target))) is { } taken)
        {
            return await StayAsync(FolderPlanProblems.NameTaken, taken.Target);
        }
        there.RemoveAll(file => Path.Exists(Full(folders, file.Target)));
        if (there.Count == 0)
        {
            return await StayAsync(FolderPlanProblems.NameTaken);
        }
        if (!undo)
        {
            var joined = from != to && await scans.FindSeriesByUrlAsync(library.Id, Full(folders, to), cancellationToken) is { Deleted: false } other && other.Id != move.SeriesId;
            var rules = library.FolderRules;
            var marked = from != to && rules.Folders.TryGetValue(from, out var kind) && kind == FolderKind.Series;
            // books that would be a series of their own in the new place
            var splits = there.Any(file => file is { BookId: not null, Loose: false } && rules.SeriesFolder(FolderRules.Parent(file.Target)) != to);
            move = move with
            {
                Joined = joined,
                MarkFrom = marked,
                MarkTo = from != to && !joined && (splits || marked && !rules.HoldsSubFolders(to)),
            };
            if (from != to && !joined)
            {
                there.AddRange(Beside(library, folders, move, there));
            }
        }
        move = move with { State = undo ? SeriesMoveStates.Undoing : SeriesMoveStates.Moving, Files = undo ? there.Select(Back).ToList() : there, Problem = null, Detail = null };
        await arrangements.SaveAsync(move, cancellationToken);
        // from here on nothing is cancelled
        return await CarryOutAsync(library, move, undo);

        async Task<bool> StayAsync(string problem, string? detail = null)
        {
            // what cannot go back stays moved, so its undo can be tried again
            await arrangements.SaveAsync(move with { State = undo ? SeriesMoveStates.Moved : SeriesMoveStates.Left, Problem = problem, Detail = detail }, cancellationToken);
            logger.LogWarning("Library {Library}: series {From} is not moved to {To}: {Problem} {Detail}", library.Name, from, to, problem, detail);
            return false;
        }
    }

    /// <summary>Moves the files of a noted series, those that did not move yet, and lets the catalogue follow. Can be repeated.</summary>
    private async Task<bool> CarryOutAsync(Library library, SeriesMove move, bool undo)
    {
        var folders = LibraryFolders.Of(library);
        var files = (undo ? move.Files.Select(Back) : move.Files).ToList();
        var (from, to) = undo ? (move.To, move.From) : (move.From, move.To);
        string? failure = null;
        var moved = new List<MovedFile>();
        foreach (var file in files.OrderBy(file => file.BookId is null))
        {
            var (source, target) = (Full(folders, file.Source), Full(folders, file.Target));
            try
            {
                if (File.Exists(source) && !Path.Exists(target))
                {
                    MoveFile(library, source, file.Target);
                    moved.Add(file);
                    archives.Invalidate(source);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                failure = exception.Message;
                logger.LogWarning("The file {Source} could not be moved to {Target}: {Reason}", source, target, exception.Message);
                if (file is { BookId: not null, Loose: false })
                {
                    MoveBack(library, folders, moved);
                    break;
                }
            }
        }
        var done = files.Where(file => !File.Exists(Full(folders, file.Source)) && File.Exists(Full(folders, file.Target))).ToList();
        if (!done.Any(file => file.BookId is not null))
        {
            await arrangements.SaveAsync(move with { State = undo ? SeriesMoveStates.Moved : SeriesMoveStates.Left, Problem = FolderPlanProblems.Failed, Detail = failure }, CancellationToken.None);
            return false;
        }

        var whole = from != to && !move.Joined && done.Any(file => file is { BookId: not null, Loose: false });
        if (from != to)
        {
            library = await MoveMarkAsync(library, move, undo);
            folders = LibraryFolders.Of(library);
        }
        var (fromUrl, toUrl) = (Full(folders, from), Full(folders, to));
        await arrangements.FollowAsync(new FollowedMove(library.Id, folders.Root, whole ? move.SeriesId : null, fromUrl, toUrl, undo, library.FolderRules.AuthorOf(to, done.Select(file => FolderRules.Parent(file.Target))),
            done.Select(file => file with { Source = Full(folders, file.Source), Target = Full(folders, file.Target) }).ToList()), CancellationToken.None);
        // the series the books go to first: one that left its old series is not missing there
        await seriesScanner.ScanSeriesFolderAsync(library, folders, toUrl, CancellationToken.None);
        if (from != to)
        {
            await seriesScanner.ScanSeriesFolderAsync(library, folders, fromUrl, CancellationToken.None);
        }
        await arrangements.SaveAsync(move with
        {
            State = undo ? SeriesMoveStates.Undone : SeriesMoveStates.Moved,
            Files = undo ? done.Select(Back).ToList() : done,
            Problem = failure is null ? null : FolderPlanProblems.Failed,
            Detail = failure,
        }, CancellationToken.None);
        logger.LogInformation("Library {Library}: {Count} files of series {Series} were moved from {From} to {To}", library.Name, done.Count, move.Title, from, to);
        return true;
    }

    /// <summary>A series that moves only in part would become two: what moved goes back</summary>
    private void MoveBack(Library library, LibraryFolders folders, List<MovedFile> moved)
    {
        foreach (var file in moved)
        {
            try
            {
                MoveFile(library, Full(folders, file.Target), file.Source);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning("The file {Source} could not be moved back: {Reason}", file.Target, exception.Message);
            }
        }
    }

    private void MoveFile(Library library, string source, string target)
    {
        using var lease = LibraryFiles.OpenSeriesFolder(library, FolderRules.Parent(target));
        var path = LibraryFiles.ResolveFile(library, lease.Path, FolderRules.Name(target));
        LibraryFiles.Move(library, source, path);
        comicFiles.ForgetCachedFile(path);
    }

    /// <summary>The mark "one series" goes with its folder (<see cref="FolderRules"/>)</summary>
    private async Task<Library> MoveMarkAsync(Library library, SeriesMove move, bool undo)
    {
        if (!move.MarkFrom && !move.MarkTo)
        {
            return library;
        }
        var marks = library.FolderRules.Folders.ToDictionary(mark => mark.Key, mark => mark.Value, StringComparer.Ordinal);
        if (move.MarkFrom)
        {
            Mark(move.From, undo);
        }
        if (move.MarkTo)
        {
            Mark(move.To, !undo);
        }
        return await libraries.UpdateAsync(library.Id, new LibraryUpdate { FolderRules = new FolderRules(library.FolderRules.Levels, marks) }, CancellationToken.None) ?? library;

        void Mark(string folder, bool set)
        {
            if (set)
            {
                marks[folder] = FolderKind.Series;
            }
            else
            {
                marks.Remove(folder);
            }
        }
    }

    /// <summary>
    /// The files beside the books of a series that moves as a whole (<c>cover.jpg</c>, <c>series.json</c>), from the folders all books leave;
    /// hidden files and links stay
    /// </summary>
    private static List<MovedFile> Beside(Library library, LibraryFolders folders, SeriesMove move, List<MovedFile> books)
    {
        var leaving = books.Select(file => file.Source).ToHashSet(StringComparer.Ordinal);
        var list = new List<MovedFile>();
        foreach (var folder in books.Where(file => !file.Loose).Select(file => FolderRules.Parent(file.Source)).Distinct(StringComparer.Ordinal))
        {
            var files = new DirectoryInfo(Full(folders, folder)).EnumerateFiles().Where(file => !file.Name.StartsWith('.') && file.LinkTarget is null).Select(file => file.Name).ToList();
            if (files.Any(name => ScannedFiles.Accepts(library, name) && !leaving.Contains(folder + "/" + name)))
            {
                continue;
            }
            list.AddRange(files.Where(name => !ScannedFiles.Accepts(library, name)).Select(name => new MovedFile(folder + "/" + name, move.To + folder[move.From.Length..] + "/" + name, null))
                .Where(file => !Path.Exists(Full(folders, file.Target))));
        }
        return list;
    }

    private static MovedFile Back(MovedFile file) => file with { Source = file.Target, Target = file.Source };

    private static string Full(LibraryFolders folders, string path) => Path.Join(folders.Root, path.Replace('/', Path.DirectorySeparatorChar));

    private static bool CanUndo(ArrangementRun run) => run.Series.Any(series => series.State == SeriesMoveStates.Moved);

    private bool IsRunning(string libraryId) => queue.IsQueued(ArrangeFilesTask.KeyOf(libraryId)) || queue.IsRunning(ArrangeFilesTask.KeyOf(libraryId));

    private void CheckIdle(string libraryId)
    {
        if (IsRunning(libraryId))
        {
            throw new ServiceException(ServiceError.Conflict, "Files of this library are being moved");
        }
    }

    private static void CheckWritable(Library library)
    {
        if (library is not { Writable: true, Unavailable: false })
        {
            throw new ServiceException(ServiceError.Conflict, "The library is not writable, or unavailable");
        }
    }

    private static void Check(Library library, FolderTarget target)
    {
        if (FolderPlanner.Problem(library.FolderRules, target) is { } problem)
        {
            throw new ServiceException(ServiceError.Conflict, problem);
        }
    }

    private async Task<Library> LibraryAsync(string id, CancellationToken cancellationToken) =>
        await libraries.GetAsync(id, LibraryAccess.All, cancellationToken) ?? throw ServiceException.NotFound();

    private static string Token(List<PlannedMove> moves)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var move in moves)
        {
            Add(move.SeriesId, move.From, move.To, move.Problem ?? "");
            foreach (var file in move.Files)
            {
                Add(file.Source, file.Target);
            }
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());

        void Add(params ReadOnlySpan<string> parts)
        {
            foreach (var part in parts)
            {
                hash.AppendData(Encoding.UTF8.GetBytes(part + "\n"));
            }
        }
    }
}
