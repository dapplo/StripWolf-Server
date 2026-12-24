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

/// <summary>What is known to be missing of one series, for its page</summary>
/// <param name="Choice">What an admin decided about it</param>
/// <param name="Numbers">Its gaps and what remotes have; null when its numbers do not run on (<see cref="GapFinder.Find"/>)</param>
/// <param name="Catalogue">What the catalogue volume it is matched to has more; null when it is not matched</param>
/// <param name="Remotes">The remote servers that are looked at</param>
/// <param name="Unreachable">The remotes that did not answer in the last look-up, with the reason</param>
/// <param name="Checks">When it was looked up on each remote</param>
public sealed record SeriesMissing(MissingChoice Choice, MissingSeries? Numbers, CatalogueMissing? Catalogue, IReadOnlyList<RemoteServer> Remotes,
    IReadOnlyDictionary<string, string> Unreachable,
    IReadOnlyList<MissingRemoteCheck> Checks);

/// <summary>The issues of a catalogue volume a series lacks, without the ignored ones; none when it is marked complete</summary>
/// <param name="CheckedDate">When the catalogue was asked for the volume's issues; null: not yet</param>
/// <param name="IssueCount">How many issues the volume has</param>
/// <param name="Missing">Those that are out, by their cover date</param>
/// <param name="Announced">Those whose cover date is still to come</param>
public sealed record CatalogueMissing(SeriesCatalogueMatch Volume, DateTime? CheckedDate, int IssueCount, IReadOnlyList<CatalogueIssue> Missing,
    IReadOnlyList<CatalogueIssue> Announced);

/// <summary>
/// Missing books (docs/missing-books.md): the numbers a series lacks, worked out from the books' numbers whenever they are asked for,
/// and which remote servers (Remote servers page) have them. The look-up runs in the background (<see cref="FindMissingBooksTask"/>,
/// network lane), a few series at a time and slowly, for a remote belongs to someone else; nothing is downloaded until an admin
/// retrieves the books, which makes them imports from a remote like any other (<see cref="RemoteImportService"/>).
/// </summary>
public sealed partial class MissingBooksService(
    IMissingBooksRepository repository,
    ICatalogueMatchRepository matches,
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
        var checks = (await repository.ChecksAsync(null, cancellationToken)).ToLookup(check => check.SeriesId, StringComparer.Ordinal);
        var books = (await repository.BooksAsync(null, cancellationToken)).ToLookup(book => book.SeriesId, StringComparer.Ordinal);
        var now = clock.GetUtcNow().UtcDateTime;
        var list = new List<MissingSeries>();
        var toCheck = 0;
        foreach (var (series, gaps, choice) in await NumberedAsync(libraryId, access, cancellationToken))
        {
            var done = checks[series.SeriesId].ToList();
            var row = Row(series, gaps, choice, remotes, done, books[series.SeriesId]);
            if (gaps.Missing.Count == 0 && row.Books.Count == 0)
            {
                // nothing is missing, and no remote is known to have a newer book
                continue;
            }
            list.Add(row);
            var missing = row.Missing;
            if (missing.Count > 0 && remotes.Any(remote => IsDue(done.FirstOrDefault(check => check.RemoteId == remote.Id), missing, now)))
            {
                toCheck++;
            }
        }
        return new MissingOverview(list, remotes, toCheck, Unreachable(remotes));
    }

    /// <summary>
    /// What is known to be missing of one series, for its page: only what is stored, no remote and no catalogue is asked. Null when
    /// the caller cannot see the series, and for a one-shot.
    /// </summary>
    public async Task<SeriesMissing?> OfSeriesAsync(string seriesId, LibraryAccess access, CancellationToken cancellationToken)
    {
        if (await repository.OneSeriesAsync(seriesId, access, cancellationToken) is not { } series)
        {
            return null;
        }
        var choice = (await repository.ChoicesAsync(cancellationToken)).GetValueOrDefault(seriesId, MissingChoice.None);
        var remotes = await remoteServers.ListAsync(cancellationToken);
        var checks = await repository.ChecksAsync(seriesId, cancellationToken);
        var numbers = GapFinder.Find(series.Numbers) is { } gaps
            ? Row(series, gaps, choice, remotes, checks, await repository.BooksAsync(seriesId, cancellationToken))
            : null;
        return new SeriesMissing(choice, numbers, await InCatalogueAsync(series, choice, cancellationToken), remotes, Unreachable(remotes), checks);
    }

    /// <summary>The issues the series lacks of the catalogue volume an admin matched it to (docs/isbn-lookup.md, "Find in catalogue"); null when it is not matched</summary>
    private async Task<CatalogueMissing?> InCatalogueAsync(SeriesNumbers series, MissingChoice choice, CancellationToken cancellationToken)
    {
        if (await matches.GetSeriesAsync(series.SeriesId, cancellationToken) is not { } volume)
        {
            return null;
        }
        if (await matches.IssueListAsync(series.SeriesId, cancellationToken) is not { } list)
        {
            return new CatalogueMissing(volume, null, 0, [], []);
        }
        // a book matched to an issue is that issue, whatever number it has here
        var matched = (await matches.BooksAsync(series.SeriesId, cancellationToken)).Values
            .Where(book => book.Source == volume.Source && book.VolumeId == volume.VolumeId).Select(book => book.IssueId).ToHashSet(StringComparer.Ordinal);
        var missing = choice.Complete ? [] : IssueLineUp.Missing([.. series.Numbers.Select(number => new IssueLineUpBook("", number))], list.Issues)
            .Where(issue => !matched.Contains(issue.Id) && !(GapFinder.Place(issue.Number) is { } place && choice.Ignored.Contains(place))).ToList();
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        return new CatalogueMissing(volume, list.CheckedDate, list.Issues.Count, [.. missing.Where(issue => !(issue.CoverDate > today))],
            [.. missing.Where(issue => issue.CoverDate > today)]);
    }

    private Dictionary<string, string> Unreachable(IReadOnlyList<RemoteServer> remotes) =>
        _unreachable.Where(entry => remotes.Any(remote => remote.Id == entry.Key)).ToDictionary(StringComparer.Ordinal);

    /// <param name="done">The look-ups of the series</param>
    /// <param name="found">The books those found; what is here meanwhile or ignored is left out</param>
    private MissingSeries Row(SeriesNumbers series, NumberGaps gaps, MissingChoice choice, IReadOnlyList<RemoteServer> remotes, IReadOnlyList<MissingRemoteCheck> done,
        IEnumerable<MissingRemoteBook> found)
    {
        var task = new FindMissingBooksTask(series.LibraryId, series.SeriesId);
        var row = new MissingSeries(series, gaps, choice, [], done.Count > 0 && done.Count >= remotes.Count ? done.Min(check => check.CheckedDate) : null,
            done.Select(check => check.Error).FirstOrDefault(error => error is not null), queue.IsImmediate(task.Key));
        if (choice.Complete)
        {
            return row;
        }
        var books = found.ToList();
        var wanted = row.Missing.ToHashSet();
        wanted.UnionWith(GapFinder.Following(gaps.Last, books.Select(book => book.Number)).Except(choice.Ignored));
        return row with { Books = [.. Ordered(books.Where(book => wanted.Contains(book.Number)))] };
    }

    /// <summary>By number, the copy to take first: one retrieved already, then a CBZ, then the larger file</summary>
    private static IEnumerable<MissingRemoteBook> Ordered(IEnumerable<MissingRemoteBook> books) =>
        books.OrderBy(book => book.Number).ThenBy(book => book.ImportState is null)
            .ThenBy(book => !book.FileName.EndsWith(".cbz", StringComparison.OrdinalIgnoreCase)).ThenByDescending(book => book.Size).ThenBy(book => book.BookId, StringComparer.Ordinal);

    /// <summary>The series whose numbers run on (<see cref="GapFinder.Find"/>), those without a gap too</summary>
    private async Task<List<(SeriesNumbers Series, NumberGaps Gaps, MissingChoice Choice)>> NumberedAsync(string? libraryId, LibraryAccess access, CancellationToken cancellationToken)
    {
        var choices = await repository.ChoicesAsync(cancellationToken);
        return (await repository.SeriesAsync(libraryId, access, cancellationToken))
            .Select(series => (Series: series, Gaps: GapFinder.Find(series.Numbers)))
            .Where(entry => entry.Gaps is not null)
            .Select(entry => (entry.Series, entry.Gaps!, choices.GetValueOrDefault(entry.Series.SeriesId, MissingChoice.None)))
            .ToList();
    }

    /// <summary>Marks a series as complete (or not) and sets its ignored numbers; false when the caller cannot see the series</summary>
    public async Task<bool> ChooseAsync(string seriesId, MissingChoice choice, LibraryAccess access, CancellationToken cancellationToken)
    {
        if (await repository.OneSeriesAsync(seriesId, access, cancellationToken) is null)
        {
            return false;
        }
        await repository.SaveChoiceAsync(seriesId, choice with { Ignored = [.. choice.Ignored.Distinct().Order()] }, cancellationToken);
        logger.LogInformation("Missing books of series {Series}: complete {Complete}, {Ignored} numbers ignored", seriesId, choice.Complete, choice.Ignored.Count);
        return true;
    }

    /// <summary>Looks a series up on every remote at once, one without a gap for newer books; false when the caller cannot see the series or its numbers do not run on</summary>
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
        await repository.OneSeriesAsync(seriesId, access, cancellationToken) is { } series && GapFinder.Find(series.Numbers) is { } gaps
            ? (series, gaps, (await repository.ChoicesAsync(cancellationToken)).GetValueOrDefault(seriesId, MissingChoice.None))
            : null;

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
        var checks = (await repository.ChecksAsync(null, cancellationToken)).ToDictionary(check => (check.SeriesId, check.RemoteId));
        var now = clock.GetUtcNow().UtcDateTime;
        var due = new List<(SeriesNumbers Series, NumberGaps Gaps, IReadOnlyList<int> Missing, List<RemoteServer> Remotes)>();
        foreach (var (series, gaps, choice) in await NumberedAsync(libraryId, LibraryAccess.All, cancellationToken))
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
        var names = remoteLibraries.ToDictionary(library => library.Id, library => library.Name, StringComparer.Ordinal);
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
                    found.Add(new MissingRemoteBook(series.SeriesId, remote.Id, choice.Book.Id, choice.Book.SeriesId, number, choice.Book.Title, choice.Book.FileName, choice.Book.Size,
                        RemoteLibrary: names.GetValueOrDefault(candidate.LibraryId, "")));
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
