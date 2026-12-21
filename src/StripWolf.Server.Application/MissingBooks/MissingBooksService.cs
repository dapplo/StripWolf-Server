using System.Text.RegularExpressions;

namespace StripWolf.Server.Application.MissingBooks;

/// <summary>A series with missing books, as the Missing books page shows it</summary>
/// <param name="Series">The series</param>
/// <param name="Gaps">Its gaps, the ignored numbers included</param>
/// <param name="Choice">What an admin decided about it</param>
/// <param name="Books">The missing and newer books remotes have, by number; the best copy of a number first</param>
/// <param name="CheckedDate">When it was last looked up on every remote (the oldest look-up); null: not on all of them yet</param>
/// <param name="Error">A look-up that failed</param>
/// <param name="Checking">A look-up a person asked for waits or runs</param>
public sealed record MissingSeries(SeriesNumbers Series, NumberGaps Gaps, MissingChoice Choice, IReadOnlyList<MissingRemoteBook> Books, DateTime? CheckedDate, string? Error,
    bool Checking)
{
    /// <summary>The missing numbers that count: none when the series is complete</summary>
    public IReadOnlyList<int> Missing => Choice.Complete ? [] : [.. Gaps.Missing.Except(Choice.Ignored)];
}

/// <summary>The Missing books page</summary>
/// <param name="Remotes">The remote servers that are looked at</param>
/// <param name="ToCheck">How many series still wait for a look-up</param>
/// <param name="Unreachable">The remotes that did not answer in the last look-up, with the reason</param>
public sealed record MissingOverview(IReadOnlyList<MissingSeries> Series, IReadOnlyList<RemoteServer> Remotes, int ToCheck, IReadOnlyDictionary<string, string> Unreachable);

/// <summary>
/// Missing books (docs/missing-books.md): the numbers a series lacks, worked out from the books' numbers whenever they are asked for,
/// and which remote servers (Remote servers page) have them. The look-up runs in the background (<see cref="FindMissingBooksTask"/>,
/// network lane), a few series at a time and slowly, for a remote belongs to someone else; nothing is downloaded until an admin
/// retrieves the books, which makes them imports from a remote like any other (<see cref="RemoteImportService"/>).
/// </summary>
public sealed partial class MissingBooksService(
    IMissingBooksRepository repository,
    ILibraryRepository libraries,
    RemoteServerService remoteServers,
    RemoteImportService remoteImports,
    TaskQueue queue,
    TimeProvider clock,
    ILogger<MissingBooksService> logger)
{
    /// <summary>A series is looked up again after this time: remotes get new books too</summary>
    public static readonly TimeSpan RecheckAfter = TimeSpan.FromDays(7);

    /// <summary>A failed look-up is tried again after this time</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromHours(12);

    /// <summary>The library's run rests this long between two series</summary>
    private static readonly TimeSpan Pace = TimeSpan.FromSeconds(1);

    /// <summary>The library's run lets the other tasks of the network lane go ahead after this time</summary>
    private static readonly TimeSpan Turn = TimeSpan.FromMinutes(1);

    /// <summary>At most this many remote series of the same name are read for one local series</summary>
    private const int MaxRemoteSeries = 5;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _unreachable = new(StringComparer.Ordinal);

    /// <summary>The series with missing numbers (of a library, or of all when null) that the caller can see, those marked complete too</summary>
    public async Task<MissingOverview> ListAsync(string? libraryId, LibraryAccess access, CancellationToken cancellationToken)
    {
        var remotes = await remoteServers.ListAsync(cancellationToken);
        var checks = (await repository.ChecksAsync(cancellationToken)).ToLookup(check => check.SeriesId, StringComparer.Ordinal);
        var books = (await repository.BooksAsync(null, cancellationToken)).ToLookup(book => book.SeriesId, StringComparer.Ordinal);
        var now = clock.GetUtcNow().UtcDateTime;
        var list = new List<MissingSeries>();
        var toCheck = 0;
        foreach (var (series, gaps, choice) in await GapsAsync(libraryId, access, cancellationToken))
        {
            var done = checks[series.SeriesId].ToList();
            var task = new FindMissingBooksTask(series.LibraryId, series.SeriesId);
            var row = new MissingSeries(series, gaps, choice, [], done.Count > 0 && done.Count >= remotes.Count ? done.Min(check => check.CheckedDate) : null,
                done.Select(check => check.Error).FirstOrDefault(error => error is not null), queue.IsImmediate(task.Key));
            var missing = row.Missing;
            var wanted = missing.ToHashSet();
            var found = books[series.SeriesId].ToList();
            wanted.UnionWith(GapFinder.Following(gaps.Last, found.Select(book => book.Number)).Except(choice.Ignored));
            list.Add(choice.Complete ? row : row with { Books = [.. Ordered(found.Where(book => wanted.Contains(book.Number)))] });
            if (missing.Count > 0 && remotes.Any(remote => IsDue(done.FirstOrDefault(check => check.RemoteId == remote.Id), missing, now)))
            {
                toCheck++;
            }
        }
        return new MissingOverview(list, remotes, toCheck, _unreachable.Where(entry => remotes.Any(remote => remote.Id == entry.Key)).ToDictionary(StringComparer.Ordinal));
    }

    /// <summary>By number, the copy to take first: one retrieved already, then a CBZ, then the larger file</summary>
    private static IEnumerable<MissingRemoteBook> Ordered(IEnumerable<MissingRemoteBook> books) =>
        books.OrderBy(book => book.Number).ThenBy(book => book.ImportState is null)
            .ThenBy(book => !book.FileName.EndsWith(".cbz", StringComparison.OrdinalIgnoreCase)).ThenByDescending(book => book.Size).ThenBy(book => book.BookId, StringComparer.Ordinal);

    private async Task<List<(SeriesNumbers Series, NumberGaps Gaps, MissingChoice Choice)>> GapsAsync(string? libraryId, LibraryAccess access, CancellationToken cancellationToken)
    {
        var choices = await repository.ChoicesAsync(cancellationToken);
        return (await repository.SeriesAsync(libraryId, access, cancellationToken))
            .Select(series => (Series: series, Gaps: GapFinder.Find(series.Numbers)))
            .Where(entry => entry.Gaps is { Missing.Count: > 0 })
            .Select(entry => (entry.Series, entry.Gaps!, choices.GetValueOrDefault(entry.Series.SeriesId, MissingChoice.None)))
            .ToList();
    }

    /// <summary>Marks a series as complete (or not) and sets its ignored numbers; false when the caller cannot see a series with gaps of this id</summary>
    public async Task<bool> ChooseAsync(string seriesId, MissingChoice choice, LibraryAccess access, CancellationToken cancellationToken)
    {
        if (await FindAsync(seriesId, access, cancellationToken) is not { } found)
        {
            return false;
        }
        await repository.SaveChoiceAsync(seriesId, choice with { Ignored = [.. choice.Ignored.Distinct().Order()] }, cancellationToken);
        logger.LogInformation("Missing books of series {Series}: complete {Complete}, {Ignored} numbers ignored", found.Series.SeriesId, choice.Complete, choice.Ignored.Count);
        return true;
    }

    /// <summary>Looks a series up on every remote at once; false when the caller cannot see a series with gaps of this id</summary>
    public async Task<bool> CheckNowAsync(string seriesId, LibraryAccess access, CancellationToken cancellationToken)
    {
        if (await FindAsync(seriesId, access, cancellationToken) is not { } found)
        {
            return false;
        }
        queue.Enqueue(new FindMissingBooksTask(found.Series.LibraryId, seriesId));
        return true;
    }

    /// <summary>
    /// Downloads books found on remotes into the import folder of the series' library, in a folder named like the series here, so the
    /// import finds it. Null when the caller cannot see the series.
    /// </summary>
    public async Task<List<RemoteImport>?> RetrieveAsync(string seriesId, IReadOnlyCollection<(string RemoteId, string BookId)> picks, LibraryAccess access,
        CancellationToken cancellationToken)
    {
        if (await FindAsync(seriesId, access, cancellationToken) is not { } found)
        {
            return null;
        }
        var wanted = picks.ToHashSet();
        var books = (await repository.BooksAsync(seriesId, cancellationToken)).Where(book => wanted.Contains((book.RemoteId, book.BookId))).ToList();
        if (books.Count == 0)
        {
            throw ServiceException.NotFound("None of these books was found on a remote server for this series");
        }
        var added = new List<RemoteImport>();
        foreach (var group in books.GroupBy(book => (book.RemoteId, book.RemoteSeriesId)))
        {
            added.AddRange(await remoteImports.PickAsync(group.Key.RemoteId, found.Series.LibraryId, group.Key.RemoteSeriesId, [.. group.Select(book => book.BookId)],
                cancellationToken, localSeries: found.Series.Title));
        }
        return added;
    }

    private async Task<(SeriesNumbers Series, NumberGaps Gaps, MissingChoice Choice)?> FindAsync(string seriesId, LibraryAccess access, CancellationToken cancellationToken) =>
        (await GapsAsync(null, access, cancellationToken)).Where(entry => entry.Series.SeriesId == seriesId)
            .Select(entry => ((SeriesNumbers, NumberGaps, MissingChoice)?)entry).FirstOrDefault();

    // ----- the look-up -----

    private static bool IsDue(MissingRemoteCheck? check, IReadOnlyList<int> missing, DateTime now) =>
        check is null || now - check.CheckedDate >= (check.Error is null ? RecheckAfter : RetryAfter) || missing.Except(check.Numbers).Any();

    /// <summary>Whether a run would look a series up (<see cref="UnfinishedWork"/>)</summary>
    public async Task<bool> HasWorkAsync(Library library, CancellationToken cancellationToken)
    {
        var remotes = await remoteServers.ListAsync(cancellationToken);
        return remotes.Count > 0 && (await DueAsync(library.Id, remotes, cancellationToken)).Count > 0;
    }

    private async Task<List<(SeriesNumbers Series, NumberGaps Gaps, IReadOnlyList<int> Missing, List<RemoteServer> Remotes)>> DueAsync(string libraryId, List<RemoteServer> remotes,
        CancellationToken cancellationToken)
    {
        var checks = (await repository.ChecksAsync(cancellationToken)).ToDictionary(check => (check.SeriesId, check.RemoteId));
        var now = clock.GetUtcNow().UtcDateTime;
        var due = new List<(SeriesNumbers Series, NumberGaps Gaps, IReadOnlyList<int> Missing, List<RemoteServer> Remotes)>();
        foreach (var (series, gaps, choice) in await GapsAsync(libraryId, LibraryAccess.All, cancellationToken))
        {
            IReadOnlyList<int> missing = choice.Complete ? [] : [.. gaps.Missing.Except(choice.Ignored)];
            if (missing.Count == 0)
            {
                continue;
            }
            var on = remotes.Where(remote => IsDue(checks.GetValueOrDefault((series.SeriesId, remote.Id)), missing, now)).ToList();
            if (on.Count > 0)
            {
                due.Add((series, gaps, missing, on));
            }
        }
        // never looked up first, then the oldest look-up
        return [.. due.OrderBy(entry => entry.Remotes.Min(remote => checks.GetValueOrDefault((entry.Series.SeriesId, remote.Id))?.CheckedDate ?? DateTime.MinValue))];
    }

    /// <summary>
    /// A run (<see cref="FindMissingBooksTask"/>): the series a person asked for on every remote, or the library's series whose
    /// look-up is due, one by one. A remote that does not answer is left out for the rest of the run.
    /// </summary>
    public async Task RunAsync(FindMissingBooksTask task, CancellationToken cancellationToken)
    {
        var remotes = await remoteServers.ListAsync(cancellationToken);
        if (remotes.Count == 0)
        {
            return;
        }
        var due = task.SeriesId is null
            ? await DueAsync(task.LibraryId, remotes, cancellationToken)
            : await FindAsync(task.SeriesId, LibraryAccess.All, cancellationToken) is { } asked
                ? [(asked.Series, asked.Gaps, [.. asked.Gaps.Missing.Except(asked.Choice.Ignored)], remotes)]
                : [];
        var locals = await libraries.ListAsync(LibraryAccess.All, cancellationToken);
        var remoteLibraries = new Dictionary<string, IReadOnlyList<RemoteLibrary>>(StringComparer.Ordinal);
        var down = new HashSet<string>(StringComparer.Ordinal);
        var started = clock.GetTimestamp();
        var checkedSeries = 0;
        var foundBooks = 0;
        foreach (var (series, gaps, missing, on) in due)
        {
            if (task.SeriesId is null && (queue.IsPaused || clock.GetElapsedTime(started) >= Turn))
            {
                logger.LogInformation("Missing books: looked up {Series} series of library {Library}, {Left} left", checkedSeries, task.LibraryId, due.Count - checkedSeries);
                queue.GiveWay(task);
                return;
            }
            foreach (var remote in on.Where(remote => !down.Contains(remote.Id)))
            {
                List<MissingRemoteBook> books = [];
                string? error = null;
                try
                {
                    if (!remoteLibraries.TryGetValue(remote.Id, out var offered))
                    {
                        // checks the remote's kind too
                        remoteLibraries[remote.Id] = offered = await remoteServers.LibrariesAsync(remote.Id, cancellationToken);
                    }
                    books = await LookUpAsync(remote, offered, series, gaps, missing, locals, cancellationToken);
                    _unreachable.TryRemove(remote.Id, out _);
                }
                catch (RemoteException exception)
                {
                    logger.LogInformation("Missing books: {Remote} could not be asked about series {Series}: {Reason}", remote.Name, series.SeriesId, exception.Message);
                    if (exception.IsFatal)
                    {
                        // not the series' fault: it stays due, and the next run asks the remote again
                        down.Add(remote.Id);
                        _unreachable[remote.Id] = exception.Message;
                        continue;
                    }
                    error = exception.Message;
                }
                catch (ServiceException)
                {
                    // the remote was deleted meanwhile
                    down.Add(remote.Id);
                    continue;
                }
                foundBooks += books.Count;
                await repository.SaveCheckAsync(new MissingRemoteCheck(series.SeriesId, remote.Id, clock.GetUtcNow().UtcDateTime, missing, error), books, cancellationToken);
            }
            checkedSeries++;
            if (down.Count >= remotes.Count)
            {
                break;
            }
            if (task.SeriesId is null)
            {
                await Task.Delay(Pace, clock, cancellationToken);
            }
        }
        if (checkedSeries > 0)
        {
            logger.LogInformation("Missing books: looked up {Series} series of library {Library} on {Remotes} remote servers, {Books} books found",
                checkedSeries, task.LibraryId, remotes.Count - down.Count, foundBooks);
        }
    }

    /// <summary>The books one remote has of the missing numbers, and those that follow the last number here</summary>
    private async Task<List<MissingRemoteBook>> LookUpAsync(RemoteServer remote, IReadOnlyList<RemoteLibrary> remoteLibraries, SeriesNumbers series, NumberGaps gaps,
        IReadOnlyList<int> missing, IReadOnlyList<Library> locals, CancellationToken cancellationToken)
    {
        var otherLanguage = remoteLibraries.Where(library => RemoteSyncMatching.InOtherLanguage(library.Name, locals).Contains(series.LibraryId))
            .Select(library => library.Id).ToHashSet(StringComparer.Ordinal);
        var keys = new[] { SeriesKey(series.Title), SeriesKey(series.Folder) }.Where(key => key.Length > 0).ToHashSet(StringComparer.Ordinal);
        var same = new Dictionary<string, RemoteSeries>(StringComparer.Ordinal);
        foreach (var search in new[] { SearchName(series.Title), SearchName(series.Folder) }.Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var page = await remoteServers.SeriesAsync(remote.Id, null, search, null, cancellationToken);
            foreach (var candidate in page.Content.Where(candidate => keys.Contains(SeriesKey(candidate.Title)) && !otherLanguage.Contains(candidate.LibraryId)))
            {
                same.TryAdd(candidate.Id, candidate);
            }
        }
        var found = new List<MissingRemoteBook>();
        foreach (var candidate in same.Values.Take(MaxRemoteSeries))
        {
            foreach (var choice in await remoteImports.BooksAsync(remote.Id, candidate.Id, cancellationToken))
            {
                // the number a server lists can be just the position in its series: the file name decides
                if (choice.Status is RemoteBookStatuses.New or RemoteBookStatuses.Picked
                    && GapFinder.Place(BookNameParser.Parse(Path.GetFileNameWithoutExtension(choice.Book.FileName)).Number) is { } number)
                {
                    found.Add(new MissingRemoteBook(series.SeriesId, remote.Id, choice.Book.Id, choice.Book.SeriesId, number, choice.Book.Title, choice.Book.FileName, choice.Book.Size));
                }
            }
        }
        var wanted = missing.ToHashSet();
        wanted.UnionWith(GapFinder.Following(gaps.Last, found.Select(book => book.Number)));
        return [.. found.Where(book => wanted.Contains(book.Number))];
    }

    /// <summary>A key to compare series names: <see cref="RemoteSyncMatching.Key"/> without an article at its start or end ("De Rode Ridder", "Rode Ridder, De")</summary>
    internal static string SeriesKey(string? name)
    {
        var key = RemoteSyncMatching.Key(name);
        var words = key.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (words.Count > 1 && LocalBookNames.Articles.Contains(words[0]))
        {
            words.RemoveAt(0);
        }
        else if (words.Count > 1 && LocalBookNames.Articles.Contains(words[^1]))
        {
            words.RemoveAt(words.Count - 1);
        }
        return string.Join(' ', words);
    }

    /// <summary>What to search a remote for: the name as written (a StripWolf Server searches the text itself), without status tags and articles</summary>
    internal static string SearchName(string? name)
    {
        var text = SeriesNameChooser.WithoutStatusTags((name ?? "").Trim()).Trim();
        if (TrailingArticle().Match(text) is { Success: true, Index: > 0 } trailing && LocalBookNames.Articles.Contains(trailing.Groups["word"].Value.ToLowerInvariant()))
        {
            return text[..trailing.Index].Trim();
        }
        return LeadingArticle().Match(text) is { Success: true } leading && LocalBookNames.Articles.Contains(leading.Groups["word"].Value.ToLowerInvariant())
            ? text[leading.Length..].Trim() : text;
    }

    [GeneratedRegex(@",\s*(?<word>\p{L}+)$")]
    private static partial Regex TrailingArticle();

    [GeneratedRegex(@"^(?<word>\p{L}+)\s+(?=\S)")]
    private static partial Regex LeadingArticle();
}
