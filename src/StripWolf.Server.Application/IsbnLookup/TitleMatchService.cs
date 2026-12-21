namespace StripWolf.Server.Application.IsbnLookup;

/// <summary>
/// Finds the ISBN of books that neither the barcode nor the OCR search could identify by searching the national library of their
/// language by title (library option <c>matchIsbnByTitle</c>, docs/isbn-lookup.md, "Matching by title"), the search "Fetch details"
/// makes for a person. Only a sure match is taken: the first candidate with a score of at least <see cref="MinScore"/> (its full title
/// and its series and number, or its publisher); measured on 195 Dutch albums with a known ISBN, 63 % got one this way, 103 the exact
/// edition, 19 another edition of the same album, and not one a wrong album. It becomes the book's ISBN with the source
/// <see cref="IsbnSources.Matched"/>, which a later barcode or OCR find replaces; a person who removes it is never overruled.
/// <para>
/// The catalogues limit title searches strictly (the DNB refused after a few at 20 s apart, and a refusal also stops the server's own
/// ISBN lookups there), so this is slow on purpose: each run (<see cref="MatchIsbnByTitleTask"/>, on the network lane) makes at most
/// one search, paced by <see cref="TitleMatchPace"/> per catalogue across all libraries, and plans the next run for when its catalogue
/// may be asked again (<see cref="PlannedTasks"/>), so the lane is free for the ISBN lookups in between. English books are left out:
/// Metron's issue search and the Library of Congress' title search were not measured as sure enough (docs/isbn-lookup.md).
/// </para>
/// </summary>
public sealed class TitleMatchService(
    ILibraryRepository libraries,
    ITitleMatchRepository matches,
    IIsbnLookupRepository lookups,
    CatalogueSearchService search,
    IBookCatalogues catalogues,
    IBarcodeReader barcodeReader,
    TitleMatchPace pace,
    TaskQueue queue,
    PlannedTasks planned,
    StripWolfOptions options,
    TimeProvider clock,
    ILogger<TitleMatchService> logger)
{
    /// <summary>The least score of a sure match (<see cref="CandidateScorer"/>: the full title 10, the series 2, the number 3, the publisher up to 2.5)</summary>
    public const double MinScore = 14;

    /// <summary>The catalogues searched in the background: the national libraries whose title searches were measured</summary>
    public static IReadOnlyList<string> Catalogues { get; } = [LookupSources.Dnb, LookupSources.Bnf, LookupSources.Kb];

    /// <summary>Books read from the waiting list per run (most runs search one; books with nothing to search are noted on the way)</summary>
    private const int ListSize = 200;

    private DateTime RetryFailedBefore => clock.GetUtcNow().UtcDateTime - TimeSpan.FromHours(Math.Max(0, options.IsbnLookup.FailedRetryHours));

    private DateTime RetryNoneBefore => clock.GetUtcNow().UtcDateTime - TimeSpan.FromDays(Math.Max(1, options.IsbnLookup.TitleMatchRetryDays));

    /// <summary>Whether a run would find books to search now (<see cref="Scanning.UnfinishedWork"/>)</summary>
    public async Task<bool> HasWorkAsync(Library library, CancellationToken cancellationToken) =>
        library is { MatchIsbnByTitle: true } && Catalogues.Any(catalogues.CanSearch)
        && (await ListAsync(library.Id, 1, cancellationToken)).Count > 0;

    private Task<List<string>> ListAsync(string libraryId, int limit, CancellationToken cancellationToken) =>
        matches.ListPendingAsync(libraryId, barcodeReader.Version, ImprintPages.Version, RetryFailedBefore, RetryNoneBefore, limit, cancellationToken);

    /// <summary>
    /// One run for a library: makes at most one search, for the first waiting book that has something to search (books without a
    /// title of their own or a catalogue for their language are noted as SKIPPED on the way); when that book's catalogue must still
    /// wait, it searches nothing. Plans the next run while books wait. Stops for an admin's pause (queued again).
    /// </summary>
    public async Task RunAsync(string libraryId, CancellationToken cancellationToken)
    {
        var library = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken);
        if (library is not { MatchIsbnByTitle: true } || !Catalogues.Any(catalogues.CanSearch))
        {
            return;
        }
        var pending = await ListAsync(libraryId, ListSize, cancellationToken);
        var skipped = 0;
        foreach (var bookId in pending)
        {
            if (queue.IsPaused)
            {
                queue.GiveWay(new MatchIsbnByTitleTask(libraryId));
                return;
            }
            if (await search.PlanAsync(bookId, null, "", LibraryAccess.All, cancellationToken) is not { } plan)
            {
                continue;
            }
            var sources = plan.Sources.Where(Catalogues.Contains).ToList();
            if (string.IsNullOrEmpty(plan.Query.Title) || plan.Query.IsEmpty || plan.Languages.Count == 0 || sources.Count == 0)
            {
                // nothing a sure match can come from: no title of its own ("Deel 02" scores 5 at most), or no language to pick the
                // catalogue by (every one would be asked, for a guess)
                await matches.RecordAsync(bookId, TitleMatchResults.Skipped, null, null, cancellationToken);
                skipped++;
                continue;
            }
            var due = NextAt(sources);
            if (due <= clock.GetUtcNow())
            {
                var answers = await Task.WhenAll(sources.Select(source => catalogues.SearchAsync(source, plan.Query, cancellationToken)));
                for (var i = 0; i < sources.Count; i++)
                {
                    pace.Searched(sources[i], answers[i].Outcome, answers[i].RetryAfter);
                }
                var result = await MatchAsync(plan, answers, cancellationToken);
                if (result == TitleMatchResults.Matched && library.LookupIsbnMetadata)
                {
                    // its details from the catalogues, as for any new ISBN
                    queue.Enqueue(new LookupIsbnTask(libraryId));
                }
                due = NextAt(sources);
            }
            // the next book waits for the next run (it may well need the same catalogue)
            planned.Plan(new MatchIsbnByTitleTask(libraryId), due);
            return;
        }
        if (skipped > 0)
        {
            logger.LogInformation("Title search in library {Library}: {Skipped} books have nothing to search (no title of their own, or no catalogue for their language)",
                library.Name, skipped);
        }
        if (pending.Count == ListSize)
        {
            // only books with nothing to search were listed: the next ones at once
            planned.Plan(new MatchIsbnByTitleTask(libraryId), clock.GetUtcNow());
        }
    }

    /// <summary>When every one of <paramref name="sources"/> may be searched again</summary>
    private DateTimeOffset NextAt(List<string> sources) => sources.Max(source => pace.NextAt(source, catalogues.BlockedUntil(source)));

    /// <summary>Takes a sure match from the answers, or records why there is none; returns the result (<see cref="TitleMatchResults"/>)</summary>
    private async Task<string> MatchAsync(BookSearchPlan plan, CatalogueSearchAnswer[] answers, CancellationToken cancellationToken)
    {
        var bookId = plan.Book.Id;
        var hits = answers.SelectMany(a => a.Hits).ToList();
        if (hits.Count == 0 && answers.Any(a => a.Outcome is CatalogueOutcome.RateLimited or CatalogueOutcome.Failed))
        {
            await matches.RecordAsync(bookId, TitleMatchResults.Failed, null, null, cancellationToken);
            return TitleMatchResults.Failed;
        }
        var candidates = await search.RankAsync(plan, hits, cancellationToken);
        var best = candidates.FirstOrDefault(c => c.Isbn.Length > 0);
        if (best is null || best != candidates[0] || best.Score < MinScore)
        {
            await matches.RecordAsync(bookId, TitleMatchResults.None, best?.Isbn, best?.Score, cancellationToken);
            return TitleMatchResults.None;
        }
        if ((await lookups.SeriesIsbnsAsync(plan.Book.SeriesId, bookId, cancellationToken)).Contains(best.Isbn, StringComparer.Ordinal))
        {
            // another book of the series has this ISBN: one of the two is the wrong album (or a duplicate), no sure match
            await matches.RecordAsync(bookId, TitleMatchResults.None, best.Isbn, best.Score, cancellationToken);
            return TitleMatchResults.None;
        }
        if (!await matches.ApplyAsync(bookId, best.Isbn, best.Score, cancellationToken))
        {
            return TitleMatchResults.None;
        }
        logger.LogInformation("Title search: book {Book} ({Title}) is {Isbn} ({Record}, score {Score:0.0})", bookId, plan.Query.Title, best.Isbn,
            best.Record.Title, best.Score);
        return TitleMatchResults.Matched;
    }

    }
