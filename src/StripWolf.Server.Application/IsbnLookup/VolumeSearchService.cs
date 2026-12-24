namespace StripWolf.Server.Application.IsbnLookup;

/// <summary>
/// Finds the issue lists of numbered series in the background (docs/missing-books.md, "Issue lists found by themselves"): each series
/// without a catalogue volume is searched for by its name in the Grand Comics Database, and a sure volume
/// (<see cref="IssueLineUp.Sure"/>) whose issues have the series' numbers becomes its volume for the issue list only
/// (<see cref="SeriesCatalogueMatch.ListOnly"/>): the series page then names what is missing. The books get nothing from it; that takes
/// an admin and "Find in catalogue" (<see cref="SeriesMatchService"/>). Runs only while a comics.org account is configured and
/// slowly: the account's daily requests are for people too.
/// </summary>
public sealed class VolumeSearchService(
    ICatalogueMatchRepository matches,
    IMissingBooksRepository missingBooks,
    ILibraryRepository libraries,
    IBookCatalogues catalogues,
    TaskQueue queue,
    PlannedTasks planned,
    StripWolfOptions options,
    TimeProvider clock,
    ILogger<VolumeSearchService> logger)
{
    /// <summary>The catalogue searched: the one that knows series of every country</summary>
    private const string Source = LookupSources.Gcd;

    /// <summary>At most this many series are searched per hour, of all libraries together: about two requests each, of 2,000 a day</summary>
    public const int SeriesPerHour = 25;

    /// <summary>A series without a sure volume is searched again after this many days</summary>
    public const int NoneRetryDays = 90;

    // the hour that is counted now; runs of the network lane follow each other, HasWorkAsync only reads
    private DateTimeOffset _hour = DateTimeOffset.MinValue;
    private int _searched;

    /// <summary>When the next series may be searched; null: now</summary>
    private DateTimeOffset? RestsUntil()
    {
        if (catalogues.BlockedUntil(Source) is { } blocked)
        {
            return blocked;
        }
        var next = _hour + TimeSpan.FromHours(1);
        return _searched >= SeriesPerHour && clock.GetUtcNow() < next ? next : null;
    }

    private bool IsOn => options.IsbnLookup.FindIssueLists && catalogues.CanSearchInBackground(Source);

    /// <summary>Whether a run would search a series now (<see cref="UnfinishedWork"/>)</summary>
    public async Task<bool> HasWorkAsync(Library library, CancellationToken cancellationToken) =>
        IsOn && RestsUntil() is null && (await DueAsync(library.Id, cancellationToken)).Count > 0;

    /// <summary>The series to search, each with its numbers: only those whose numbers run on (no reading orders, no single books)</summary>
    private async Task<List<(VolumeSearchSeries Series, List<int> Numbers)>> DueAsync(string libraryId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var due = await matches.ListVolumeSearchesAsync(libraryId, now - TimeSpan.FromHours(Math.Max(1, options.IsbnLookup.FailedRetryHours)),
            now - TimeSpan.FromDays(NoneRetryDays), cancellationToken);
        if (due.Count == 0)
        {
            return [];
        }
        var numbers = (await missingBooks.SeriesAsync(libraryId, LibraryAccess.All, cancellationToken))
            .Where(series => GapFinder.Find(series.Numbers) is not null)
            .ToDictionary(series => series.SeriesId, series => series.Numbers.Select(GapFinder.Place).OfType<int>().Distinct().ToList(), StringComparer.Ordinal);
        return [.. due.Where(series => numbers.ContainsKey(series.SeriesId)).Select(series => (series, numbers[series.SeriesId]))];
    }

    /// <summary>A run (<see cref="FindIssueListsTask"/>): searches the series that are due until the hour's share is used up, then plans the next run</summary>
    public async Task RunAsync(FindIssueListsTask task, CancellationToken cancellationToken)
    {
        if (!IsOn || await libraries.GetAsync(task.LibraryId, LibraryAccess.All, cancellationToken) is not { } library)
        {
            return;
        }
        var due = await DueAsync(task.LibraryId, cancellationToken);
        var searched = 0;
        var found = 0;
        foreach (var (series, numbers) in due)
        {
            if (queue.IsPaused)
            {
                queue.GiveWay(task);
                break;
            }
            if (RestsUntil() is { } until)
            {
                planned.Plan(task, until);
                break;
            }
            var now = clock.GetUtcNow();
            if (now >= _hour + TimeSpan.FromHours(1))
            {
                (_hour, _searched) = (now, 0);
            }
            _searched++;
            searched++;
            if (await SearchAsync(series, numbers, library, cancellationToken))
            {
                found++;
            }
        }
        if (searched > 0)
        {
            logger.LogInformation("Issue lists: searched {Searched} series of library {Library} in {Source}, {Found} found, {Left} left", searched, library.Name, Source,
                found, due.Count - searched);
        }
    }

    private async Task<bool> SearchAsync(VolumeSearchSeries series, List<int> numbers, Library library, CancellationToken cancellationToken)
    {
        var (name, year) = IssueLineUp.SplitYear(series.Title);
        year ??= IssueLineUp.SplitYear(series.Folder).Year;
        var languages = SeriesMatchService.Languages(series.Language, library);
        var volumes = await catalogues.SearchVolumesAsync(Source, MissingBooks.MissingBooksService.SearchName(name), new CatalogueVolumeFilter(languages, year), cancellationToken);
        if (IsProblem(volumes.Outcome))
        {
            await FailedAsync(series, volumes.Outcome, cancellationToken);
            return false;
        }
        if (IssueLineUp.Sure(volumes.Items, name, year, numbers) is { } volume)
        {
            var issues = await catalogues.IssuesAsync(Source, volume.Id, cancellationToken);
            if (IsProblem(issues.Outcome))
            {
                await FailedAsync(series, issues.Outcome, cancellationToken);
                return false;
            }
            if (IssueLineUp.Covers(issues.Items, numbers))
            {
                await matches.SaveVolumeSearchAsync(series.SeriesId, series.Title, VolumeSearchResults.Found,
                    new SeriesCatalogueMatch(series.SeriesId, Source, volume.Id, volume.Name, volume.YearBegan, clock.GetUtcNow().UtcDateTime, ListOnly: true), issues.Items,
                    cancellationToken);
                logger.LogDebug("Issue lists: series {Series} is {Source} volume {Volume} ({Name})", series.SeriesId, Source, volume.Id, volume.Name);
                return true;
            }
        }
        await matches.SaveVolumeSearchAsync(series.SeriesId, series.Title, VolumeSearchResults.None, null, [], cancellationToken);
        return false;
    }

    private static bool IsProblem(CatalogueOutcome outcome) => outcome is CatalogueOutcome.Failed or CatalogueOutcome.RateLimited;

    /// <summary>A rate limit is not the series' fault: it stays due, and the run ends at the block</summary>
    private Task FailedAsync(VolumeSearchSeries series, CatalogueOutcome outcome, CancellationToken cancellationToken) => outcome == CatalogueOutcome.RateLimited
        ? Task.CompletedTask
        : matches.SaveVolumeSearchAsync(series.SeriesId, series.Title, VolumeSearchResults.Failed, null, [], cancellationToken);
}
